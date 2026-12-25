using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content;
using Tharga.Communication.Client;
using Tharga.Communication.Client.Communication;

namespace Quilt4Net.Toolkit.Live;

/// <summary>
/// Keeps the content in memory right: subscribes whenever the SignalR connection opens, loads what may have
/// changed before the subscription started, and takes the pushed changes into use.
/// </summary>
/// <remarks>
/// Subscribing comes before loading, so a change made in between is pushed and none is lost. The host counts
/// as live once that load is done. Messages are handled in parallel, so the server's times decide their order.
/// </remarks>
internal sealed class LiveContentService : BackgroundService
{
    private const double RetrySpread = 0.2;

    private readonly SubscriptionSender<ContentSubscription> _sender;
    private readonly ISignalRHostedService _connection;
    private readonly IContentStore _store;
    private readonly ContentDeliveryService _delivery;
    private readonly LiveContentOptions _options;
    private readonly ILogger<LiveContentService> _logger;
    private readonly string _address;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly CancellationTokenSource _stopped = new();
    private readonly Lock _lock = new();
    private DateTime _changedUtc = DateTime.MinValue;
    private DateTime _startedUtc = DateTime.MinValue;
    private DateTime _endedUtc = DateTime.MinValue;
    private int _subscription;
    private string _reason;

    public LiveContentService(
        IClientCommunication client,
        ISignalRHostedService connection,
        IContentStore store,
        ContentDeliveryService delivery,
        IOptions<LiveContentOptions> options,
        IOptions<ContentOptions> contentOptions,
        ILogger<LiveContentService> logger)
    {
        _sender = new SubscriptionSender<ContentSubscription>(() => store.Subscription, client.PostAsync);
        _connection = connection;
        _store = store;
        _delivery = delivery;
        _options = options.Value;
        _logger = logger;
        _address = contentOptions.Value.Quilt4NetAddress;

        _delivery.Use(ContentDelivery.Connecting);
        _connection.HubConnectionStateChangedEvent += OnConnectionChanged;
        _store.SubscriptionChanged += OnSubscriptionChanged;
    }

    public override void Dispose()
    {
        _connection.HubConnectionStateChangedEvent -= OnConnectionChanged;
        _store.SubscriptionChanged -= OnSubscriptionChanged;
        _stopped.Cancel();
        base.Dispose();
    }

    internal void Start(ContentSubscriptionStarted started)
    {
        int subscription;
        lock (_lock)
        {
            if (started.StartedUtc <= _endedUtc) return;
            if (started.StartedUtc > _startedUtc) _startedUtc = started.StartedUtc;
            _reason = null;
            subscription = _subscription;
        }

        _ = LoadAsync(started.Sets, TimeSpan.Zero, subscription);
    }

    internal void Receive(ContentUpdate update) => _store.Apply(update);

    internal void Reload(ContentReload reload)
    {
        int subscription;
        lock (_lock)
        {
            if (reload.ChangedUtc > _changedUtc) _changedUtc = reload.ChangedUtc;
            subscription = _subscription;
        }

        var sets = _store.Subscription.Sets.Select(x => new ContentSetStarted { Application = x.Application, LanguageKey = x.LanguageKey, SinceUtc = reload.ChangedUtc }).ToArray();
        _ = LoadAsync(sets, reload.Within * Random.Shared.NextDouble(), subscription);
    }

    internal void End(ContentSubscriptionEnded ended)
    {
        lock (_lock)
        {
            if (ended.EndedUtc < _startedUtc) return;
            _endedUtc = ended.EndedUtc;
        }

        NotLive(ended.Reason);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _stopped.Cancel();
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = _options.ConnectTimeout;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            wait = _options.RetryInterval * (1 - RetrySpread + 2 * RetrySpread * Random.Shared.NextDouble());
            lock (_lock)
            {
                if (_delivery.Status.Delivery == ContentDelivery.Live) continue;
                _delivery.Use(ContentDelivery.Periodic, NotPushed);
            }

            await SubscribeAsync();
        }
    }

    private string NotPushed
    {
        get
        {
            if (_connection.State != HubConnectionState.Connected) return $"There is no SignalR connection to {_address}.";
            return _reason ?? $"{_address} took the SignalR connection but has not said that it pushes content.";
        }
    }

    private async Task LoadAsync(IReadOnlyCollection<ContentSetStarted> sets, TimeSpan delay, int subscription)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, _stopped.Token);
            await _loading.WaitAsync(_stopped.Token);
            try
            {
                DateTime changedUtc;
                lock (_lock) changedUtc = _changedUtc;

                // A reload that failed is still owed, whatever the time the subscription started from.
                var due = sets.Select(x => x.SinceUtc < changedUtc ? x with { SinceUtc = changedUtc } : x).ToArray();
                var problem = await _store.ReloadAsync(due, _stopped.Token);
                lock (_lock)
                {
                    if (subscription != _subscription || _connection.State != HubConnectionState.Connected) return;

                    _reason = problem == null ? null : $"Loading the content failed: {problem}";
                    _delivery.Use(problem == null ? ContentDelivery.Live : ContentDelivery.Periodic, _reason);
                }
            }
            finally
            {
                _loading.Release();
            }
        }
        catch (OperationCanceledException) when (_stopped.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Loading content for the live connection failed: {Message}", e.Message);
        }
    }

    private void OnConnectionChanged(object sender, HubConnectionStateChangedEventArgs e)
    {
        if (_stopped.IsCancellationRequested) return;

        if (e.After == HubConnectionState.Connected)
        {
            lock (_lock)
            {
                _subscription++;
                _reason = null;
            }

            _ = SubscribeAsync();
        }
        else if (_delivery.Status.Delivery == ContentDelivery.Live)
        {
            NotLive(null);
        }
    }

    private void OnSubscriptionChanged(object sender, EventArgs e) => _ = SubscribeAsync();

    /// <summary>Also makes a load that is still running for the subscription so far not report the host as live.</summary>
    private void NotLive(string reason)
    {
        lock (_lock)
        {
            _subscription++;
            _reason = reason;
            _delivery.Use(ContentDelivery.Periodic, NotPushed);
        }
    }

    private async Task SubscribeAsync()
    {
        if (_connection.State != HubConnectionState.Connected) return;

        try
        {
            await _sender.SendAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning("Subscribing to content changes failed: {Message}", e.Message);
        }
    }
}
