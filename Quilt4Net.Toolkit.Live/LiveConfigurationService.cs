using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.Client;
using Tharga.Communication.Client.Communication;

namespace Quilt4Net.Toolkit.Live;

/// <summary>
/// Keeps the configuration in memory right: subscribes whenever the SignalR connection opens, takes the
/// pushed sets into use, and reads every set at an interval while nothing is pushed.
/// </summary>
/// <remarks>
/// The host counts as live from the first set the server pushes on a connection, not from the connection
/// itself: a server that accepts the connection but pushes nothing would otherwise go unnoticed.
/// </remarks>
internal sealed class LiveConfigurationService : BackgroundService
{
    private const double PollSpread = 0.2;

    private readonly IClientCommunication _client;
    private readonly ISignalRHostedService _connection;
    private readonly IConfigurationStore _store;
    private readonly ConfigurationDeliveryService _delivery;
    private readonly LiveConfigurationOptions _options;
    private readonly ILogger<LiveConfigurationService> _logger;
    private readonly string _address;
    private volatile ConfigurationSubscriptionEnded _ended;
    private volatile bool _stopping;

    public LiveConfigurationService(
        [FromKeyedServices(LiveConfigurationRegistration.ClientName)] IClientCommunication client,
        [FromKeyedServices(LiveConfigurationRegistration.ClientName)] ISignalRHostedService connection,
        IConfigurationStore store,
        ConfigurationDeliveryService delivery,
        IOptions<LiveConfigurationOptions> options,
        IOptions<RemoteConfigurationOptions> remoteOptions,
        ILogger<LiveConfigurationService> logger)
    {
        _client = client;
        _connection = connection;
        _store = store;
        _delivery = delivery;
        _options = options.Value;
        _logger = logger;
        _address = remoteOptions.Value.Quilt4NetAddress;

        _delivery.Use(ConfigurationDelivery.Connecting);
        _connection.HubConnectionStateChangedEvent += OnConnectionChanged;
        _store.SubscriptionChanged += OnSubscriptionChanged;
    }

    public override void Dispose()
    {
        _connection.HubConnectionStateChangedEvent -= OnConnectionChanged;
        _store.SubscriptionChanged -= OnSubscriptionChanged;
        base.Dispose();
    }

    internal void Receive(ConfigurationSnapshot snapshot)
    {
        _store.Apply(snapshot);
        if (_connection.State != HubConnectionState.Connected) return;
        if (_ended?.EndedUtc >= snapshot.Configuration.ResolvedUtc) return;

        _ended = null;
        _delivery.Use(ConfigurationDelivery.Live);
    }

    internal void End(ConfigurationSubscriptionEnded ended)
    {
        _ended = ended;
        Poll(ended.Reason);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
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
                wait = NextPoll();
                if (_delivery.Status.Delivery == ConfigurationDelivery.Live) continue;

                var problem = await _store.ReloadAsync(stoppingToken);
                if (_delivery.Status.Delivery == ConfigurationDelivery.Live) continue;

                Poll(problem ?? NotPushed);
                if (problem == null) await SubscribeAsync();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Reading the configuration while the live connection is down failed: {Message}", e.Message);
            }
        }
    }

    private string NotPushed
    {
        get
        {
            if (_connection.State != HubConnectionState.Connected) return $"There is no SignalR connection to {_address}.";
            return _ended?.Reason ?? $"{_address} took the SignalR connection but has not sent any values on it.";
        }
    }

    private void OnConnectionChanged(object sender, HubConnectionStateChangedEventArgs e)
    {
        if (_stopping) return;

        if (e.After == HubConnectionState.Connected)
            _ = SubscribeAsync();
        else if (_delivery.Status.Delivery == ConfigurationDelivery.Live)
            Poll(NotPushed);
    }

    private void OnSubscriptionChanged(object sender, EventArgs e) => _ = SubscribeAsync();

    private void Poll(string problem) => _delivery.Use(ConfigurationDelivery.Polling, problem, _options.PollInterval);

    private async Task SubscribeAsync()
    {
        if (_connection.State != HubConnectionState.Connected) return;

        try
        {
            await _client.PostAsync(_store.Subscription);
        }
        catch (Exception e)
        {
            _logger.LogWarning("Subscribing to configuration changes failed: {Message}", e.Message);
        }
    }

    private TimeSpan NextPoll() => _options.PollInterval * (1 - PollSpread + 2 * PollSpread * Random.Shared.NextDouble());
}
