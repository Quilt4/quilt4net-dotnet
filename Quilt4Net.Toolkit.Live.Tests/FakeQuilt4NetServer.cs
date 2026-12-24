using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content;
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
    private readonly ConcurrentDictionary<string, (ContentSubscription Subscription, ContentSetStarted[] Sets)> _content = new();
    private WebApplication _app;

    private FakeQuilt4NetServer(bool withHub) => _withHub = withHub;

    public string Address { get; private set; }
    public ConcurrentDictionary<(string Application, string Key), string> Values { get; } = new();
    public ConcurrentQueue<string> HttpCalls { get; } = new();
    public int StatusCode { get; set; } = StatusCodes.Status200OK;
    public bool AnswersSubscriptions { get; set; } = true;
    public IReadOnlyCollection<ConfigurationSubscription> Subscriptions => _subscriptions.Values.ToArray();
    public IReadOnlyCollection<string> ConfigurationConnections => _subscriptions.Keys.ToArray();

    public ConcurrentDictionary<(string Application, Guid LanguageKey, string Key), string> Texts { get; } = new();
    public bool KnowsContent { get; set; } = true;
    public IReadOnlyCollection<ContentSubscription> ContentSubscriptions => _content.Values.Select(x => x.Subscription).ToArray();
    public IReadOnlyCollection<string> ContentConnections => _content.Keys.ToArray();

    /// <summary>When each language was last read for a bulk load.</summary>
    public ConcurrentDictionary<Guid, DateTime> Loads { get; } = new();

    /// <summary>Whether the language was read for a load after its changes began to be pushed.</summary>
    public bool IsLoadedSincePushed(Guid languageKey) =>
        _content.Values.SelectMany(x => x.Sets).FirstOrDefault(x => x.LanguageKey == languageKey) is { } set && Loads.TryGetValue(languageKey, out var loadedUtc) && loadedUtc >= set.SinceUtc;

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
        _app.MapGet("/Api/Content/all/{application}/{environment}/{languageKey:guid}", (string application, Guid languageKey) => Answer($"all {application}", AllTexts(application, languageKey)));
        _app.MapGet("/Api/Content/{key}", (string key) => Answer("text", Text(System.Text.Json.JsonSerializer.Deserialize<GetContentRequest>(Convert.FromBase64String(System.Net.WebUtility.UrlDecode(key))))));
        await _app.StartAsync();
        Address = _app.Urls.Single();
    }

    public async Task StopAsync()
    {
        _subscriptions.Clear();
        _content.Clear();
        await _app.StopAsync(new CancellationToken(true));
        await _app.DisposeAsync();
    }

    public async Task PushAsync()
    {
        foreach (var (connectionId, subscription) in _subscriptions) await AnswerAsync(connectionId, subscription);
    }

    public Task EndAsync(string reason) =>
        Task.WhenAll(_subscriptions.Keys.Select(x => Communication.PostAsync(x, new ConfigurationSubscriptionEnded { Reason = reason, EndedUtc = DateTime.UtcNow })));

    /// <summary>Changes a text the way an editor does, and pushes it. A null text removes the key.</summary>
    public async Task ChangeAsync(string application, Guid languageKey, string key, string text)
    {
        if (text == null) Texts.TryRemove((application, languageKey, key), out _);
        else Texts[(application, languageKey, key)] = text;

        var now = DateTime.UtcNow;
        foreach (var (connectionId, (_, sets)) in _content)
        {
            if (!sets.Any(x => x.Application == application && x.LanguageKey == languageKey)) continue;

            await Communication.PostAsync(connectionId, new ContentUpdate
            {
                Application = application,
                LanguageKey = languageKey,
                Items = text == null ? [] : [new ContentItem { Key = key, Value = text }],
                RemovedKeys = text == null ? [key] : [],
                ValidTo = now.AddMinutes(10),
                ResolvedUtc = now
            });
        }
    }

    public Task ReloadContentAsync() =>
        Task.WhenAll(_content.Keys.Select(x => Communication.PostAsync(x, new ContentReload { ChangedUtc = DateTime.UtcNow, Within = TimeSpan.FromMilliseconds(50) })));

    public Task EndContentAsync(string reason) =>
        Task.WhenAll(_content.Keys.Select(x => Communication.PostAsync(x, new ContentSubscriptionEnded { Reason = reason, EndedUtc = DateTime.UtcNow })));

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private IServerCommunication Communication => _app.Services.GetRequiredService<IServerCommunication>();

    private async Task SubscribeAsync(string connectionId, ConfigurationSubscription subscription)
    {
        _subscriptions[connectionId] = subscription;
        if (AnswersSubscriptions) await AnswerAsync(connectionId, subscription);
    }

    private async Task SubscribeAsync(string connectionId, ContentSubscription subscription)
    {
        if (!KnowsContent) return;

        var before = _content.TryGetValue(connectionId, out var known) ? known.Sets : [];
        var sets = subscription.Sets
            .Select(x => before.FirstOrDefault(b => b.Application == x.Application && b.LanguageKey == x.LanguageKey)
                         ?? new ContentSetStarted { Application = x.Application, LanguageKey = x.LanguageKey, SinceUtc = DateTime.UtcNow })
            .ToArray();
        _content[connectionId] = (subscription, sets);
        await Communication.PostAsync(connectionId, new ContentSubscriptionStarted { Sets = sets, StartedUtc = DateTime.UtcNow });
    }

    private GetAllContentResponse AllTexts(string application, Guid languageKey)
    {
        var resolvedUtc = DateTime.UtcNow;
        Loads[languageKey] = resolvedUtc;
        return new GetAllContentResponse
        {
            ResolvedUtc = resolvedUtc,
            ValidTo = resolvedUtc.AddMinutes(10),
            Items = Texts.Where(x => x.Key.Application == application && x.Key.LanguageKey == languageKey).Select(x => new ContentItem { Key = x.Key.Key, Value = x.Value }).ToArray()
        };
    }

    private GetContentResponse Text(GetContentRequest request)
    {
        var resolvedUtc = DateTime.UtcNow;
        return new GetContentResponse { ResolvedUtc = resolvedUtc, ValidTo = resolvedUtc.AddMinutes(10), Value = Texts.GetOrAdd((request.Application, request.LanguageKey, request.Key), request.DefaultValue) };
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

    private sealed class ContentSubscriptionHandler(FakeQuilt4NetServer server) : PostMessageHandlerBase<ContentSubscription>
    {
        public override Task Handle(ContentSubscription message) => server.SubscribeAsync(ConnectionId, message);
    }

    private sealed class ClientStateService(IServiceProvider serviceProvider, IOptions<CommunicationOptions> options) : ClientStateServiceBase<ClientConnectionInfo>(serviceProvider, options)
    {
        protected override ClientConnectionInfo Build(IClientConnectionInfo info) => (ClientConnectionInfo)info;
        protected override ClientConnectionInfo BuildDisconnect(ClientConnectionInfo info, DateTime disconnectTime) => info with { IsConnected = false, DisconnectTime = disconnectTime };
    }
}
