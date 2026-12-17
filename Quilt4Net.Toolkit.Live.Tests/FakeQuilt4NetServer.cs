using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Tharga.Communication.MessageHandler;
using Tharga.Communication.Server;
using Tharga.Communication.Server.Communication;

namespace Quilt4Net.Toolkit.Live.Tests;

/// <summary>
/// A server that speaks to the toolkit the way Quilt4Net does: the hub answers a subscription with one set
/// per application, and the same set can be read over HTTP. It can go away and come back on its address.
/// </summary>
internal sealed class FakeQuilt4NetServer : IAsyncDisposable
{
    private readonly bool _withHub;
    private readonly ConcurrentDictionary<string, ConfigurationSubscription> _subscriptions = new();
    private WebApplication _app;

    private FakeQuilt4NetServer(bool withHub) => _withHub = withHub;

    public string Address { get; private set; }
    public ConcurrentDictionary<(string Application, string Key), string> Values { get; } = new();
    public ConcurrentQueue<string> HttpCalls { get; } = new();
    public int StatusCode { get; set; } = StatusCodes.Status200OK;
    public bool AnswersSubscriptions { get; set; } = true;
    public IReadOnlyCollection<ConfigurationSubscription> Subscriptions => _subscriptions.Values.ToArray();

    public static async Task<FakeQuilt4NetServer> StartAsync(bool withHub = true)
    {
        var server = new FakeQuilt4NetServer(withHub);
        await server.StartAgainAsync();
        return server;
    }

    public async Task StartAgainAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(this);
        if (_withHub)
        {
            builder.AddThargaCommunicationServer(o =>
            {
                o.AdditionalAssemblies = [typeof(FakeQuilt4NetServer).Assembly];
                o.RegisterClientStateService<ClientStateService>();
                o.RegisterClientRepository<MemoryClientRepository<ClientConnectionInfo>, ClientConnectionInfo>();
            });
        }

        _app = builder.Build();
        _app.Urls.Add(Address ?? "http://127.0.0.1:0");
        if (_withHub) _app.UseThargaCommunicationServer(ConfigurationHub.Path);
        _app.MapGet("/Api/Configuration/resolved", (string application) => Answer("set", Set(application)));
        _app.MapGet("/Api/Configuration/{key}", (string key) => Answer("key", new FeatureToggleResponse { Value = null, ValidTo = DateTime.UtcNow.AddMinutes(10), ResolvedUtc = DateTime.UtcNow }));
        await _app.StartAsync();
        Address = _app.Urls.Single();
    }

    public async Task StopAsync()
    {
        _subscriptions.Clear();
        await _app.StopAsync(new CancellationToken(true));
        await _app.DisposeAsync();
    }

    public async Task PushAsync()
    {
        foreach (var (connectionId, subscription) in _subscriptions) await AnswerAsync(connectionId, subscription);
    }

    public Task EndAsync(string reason) =>
        Task.WhenAll(_subscriptions.Keys.Select(x => Communication.PostAsync(x, new ConfigurationSubscriptionEnded { Reason = reason, EndedUtc = DateTime.UtcNow })));

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private IServerCommunication Communication => _app.Services.GetRequiredService<IServerCommunication>();

    private async Task SubscribeAsync(string connectionId, ConfigurationSubscription subscription)
    {
        _subscriptions[connectionId] = subscription;
        if (AnswersSubscriptions) await AnswerAsync(connectionId, subscription);
    }

    private async Task AnswerAsync(string connectionId, ConfigurationSubscription subscription)
    {
        foreach (var application in subscription.Applications)
        {
            await Communication.PostAsync(connectionId, new ConfigurationSnapshot { Application = application, Configuration = Set(application) });
        }
    }

    private IResult Answer(string call, object body)
    {
        HttpCalls.Enqueue(call);
        return StatusCode == StatusCodes.Status200OK ? Results.Ok(body) : Results.StatusCode(StatusCode);
    }

    private GetResolvedConfigurationResponse Set(string application)
    {
        var resolvedUtc = DateTime.UtcNow;
        var validTo = resolvedUtc.AddMinutes(10);
        return new GetResolvedConfigurationResponse
        {
            ResolvedUtc = resolvedUtc,
            ValidTo = validTo,
            Items = Values.Where(x => x.Key.Application == (application ?? string.Empty)).Select(x => new ResolvedConfigurationItem { Key = x.Key.Key, Value = x.Value, ValidTo = validTo }).ToArray()
        };
    }

    private sealed class SubscriptionHandler(FakeQuilt4NetServer server) : PostMessageHandlerBase<ConfigurationSubscription>
    {
        public override Task Handle(ConfigurationSubscription message) => server.SubscribeAsync(ConnectionId, message);
    }

    private sealed class ClientStateService(IServiceProvider serviceProvider, IOptions<CommunicationOptions> options) : ClientStateServiceBase<ClientConnectionInfo>(serviceProvider, options)
    {
        protected override ClientConnectionInfo Build(IClientConnectionInfo info) => (ClientConnectionInfo)info;
        protected override ClientConnectionInfo BuildDisconnect(ClientConnectionInfo info, DateTime disconnectTime) => info with { IsConnected = false, DisconnectTime = disconnectTime };
    }
}
