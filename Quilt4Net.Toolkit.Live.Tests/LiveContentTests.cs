using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Live.Tests;

/// <summary>
/// Live content against a real SignalR server in the process: a change shows without a call, and nothing
/// that changed while the connection was away is missed.
/// </summary>
public class LiveContentTests
{
    private const string App = "Shop";
    private const string Key = "Page.Title";
    private static readonly Guid English = Guid.Empty;
    private static readonly Guid Swedish = Guid.NewGuid();

    [Fact]
    public async Task A_change_on_the_server_shows_without_the_host_asking()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Texts[(App, Swedish, Key)] = "Gammal";
        using var host = await StartHostAsync(server);
        await host.LoadAsync(Swedish);
        await Eventually(() => host.IsLiveWith(server, Swedish));
        (await host.ReadAsync(Swedish)).Should().Be("Gammal");
        server.HttpCalls.Clear();

        await server.ChangeAsync(App, Swedish, Key, "Ny");

        await EventuallyAsync(async () => await host.ReadAsync(Swedish) == "Ny");
        server.HttpCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_deleted_key_falls_back_to_the_hosts_own_default()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Texts[(App, English, Key)] = "Edited";
        using var host = await StartHostAsync(server);
        await host.LoadAsync(English);
        await Eventually(() => host.IsLiveWith(server, English));

        await server.ChangeAsync(App, English, Key, null);

        await EventuallyAsync(async () => await host.ReadAsync(English) == "the default");
    }

    [Fact]
    public async Task A_language_loaded_later_is_pushed_too_and_the_first_is_not_loaded_again()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server);
        await host.LoadAsync(English);
        await Eventually(() => host.IsLiveWith(server, English));
        var loaded = server.Loads[English];

        await host.LoadAsync(Swedish);
        await Eventually(() => host.IsLiveWith(server, Swedish));
        server.ContentSubscriptions.Single().Sets.Should().HaveCount(2);
        await server.ChangeAsync(App, Swedish, Key, "Ny");

        await EventuallyAsync(async () => await host.ReadAsync(Swedish) == "Ny");
        server.Loads[English].Should().Be(loaded);
    }

    [Fact]
    public async Task After_a_lost_connection_the_host_has_what_changed_meanwhile()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Texts[(App, Swedish, Key)] = "Gammal";
        server.Texts[(App, Swedish, "Removed")] = "Borttagen";
        using var host = await StartHostAsync(server);
        await host.LoadAsync(Swedish);
        await Eventually(() => host.IsLiveWith(server, Swedish));

        await server.StopAsync();
        await Eventually(() => host.Status.Delivery == ContentDelivery.Periodic);
        host.Status.Problem.Should().Contain("no SignalR connection");
        (await host.ReadAsync(Swedish)).Should().Be("Gammal", "the last text is kept while the server is away");

        server.Texts[(App, Swedish, Key)] = "Ny";
        server.Texts.TryRemove((App, Swedish, "Removed"), out _);
        await server.StartAgainAsync();
        await Eventually(() => host.Status.Delivery == ContentDelivery.Live);

        host.Status.Problem.Should().BeNull();
        host.Remote.GetCachedEntries(Swedish).Should().ContainSingle().Which.Value.Should().Be("Ny");
    }

    [Fact]
    public async Task A_reload_costs_one_call_for_each_language()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server);
        await host.LoadAsync(Swedish);
        await Eventually(() => host.IsLiveWith(server, Swedish));
        server.HttpCalls.Clear();
        for (var i = 0; i < 1000; i++) server.Texts[(App, Swedish, $"Key.{i}")] = $"Text {i}";

        await server.ReloadContentAsync();

        await Eventually(() => host.Remote.GetCachedEntries(Swedish).Count == 1000);
        server.HttpCalls.Should().Equal($"all {App}");
        host.Status.Delivery.Should().Be(ContentDelivery.Live);
    }

    [Fact]
    public async Task A_load_that_fails_is_tried_again_and_the_host_is_not_live_until_it_works()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.StatusCode = StatusCodes.Status500InternalServerError;
        using var host = await StartHostAsync(server);
        await host.LoadAsync(Swedish);
        await Eventually(() => host.Status.Problem?.Contains("500") == true);
        host.Status.Delivery.Should().Be(ContentDelivery.Periodic);

        server.Texts[(App, Swedish, Key)] = "Ny";
        server.StatusCode = StatusCodes.Status200OK;

        await Eventually(() => host.Status.Delivery == ContentDelivery.Live);
        (await host.ReadAsync(Swedish)).Should().Be("Ny");
    }

    [Fact]
    public async Task When_the_server_stops_pushing_the_reason_is_shown_and_a_new_subscription_is_tried()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ContentDelivery.Live);

        server.KnowsContent = false;
        await server.EndContentAsync("Content is switched off for the team.");
        await Eventually(() => host.Status is { Delivery: ContentDelivery.Periodic, Problem: "Content is switched off for the team." });

        server.KnowsContent = true;
        await Eventually(() => host.Status.Delivery == ContentDelivery.Live);
    }

    [Fact]
    public async Task A_server_that_does_not_push_content_leaves_live_configuration_as_it_was()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.KnowsContent = false;
        using var host = await StartHostAsync(server, withConfiguration: true);
        server.Texts[(App, Swedish, Key)] = "Text";

        await host.LoadAsync(Swedish);
        await Eventually(() => host.Status.Problem?.Contains("has not said that it pushes content") == true);

        host.Status.Delivery.Should().Be(ContentDelivery.Periodic);
        host.Configuration.Delivery.Should().Be(ConfigurationDelivery.Live);
        (await host.ReadAsync(Swedish)).Should().Be("Text");
    }

    [Theory]
    [InlineData("test-key", true)]
    [InlineData("other-key", false)]
    public async Task Configuration_and_content_share_a_connection_when_the_key_is_the_same(string contentKey, bool shared)
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server, contentKey, withConfiguration: true);

        await Eventually(() => host.Status.Delivery == ContentDelivery.Live && host.Configuration.Delivery == ConfigurationDelivery.Live);

        server.ContentConnections.Concat(server.ConfigurationConnections).Distinct().Should().HaveCount(shared ? 1 : 2);
    }

    [Fact]
    public async Task Without_an_api_key_no_connection_is_tried()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server, apiKey: "");

        host.Status.Delivery.Should().Be(ContentDelivery.NoApiKey);
        host.Services.GetServices<IHostedService>().Should().NotContain(x => x.GetType().Assembly == typeof(LiveContentRegistration).Assembly);
    }

    [Fact]
    public void Registered_before_content_it_says_what_is_missing()
    {
        var register = () => new ServiceCollection().AddQuilt4NetLiveContent(null);

        register.Should().Throw<InvalidOperationException>().WithMessage("*AddQuilt4NetContent*");
    }

    private static async Task<RunningHost> StartHostAsync(FakeQuilt4NetServer server, string apiKey = "test-key", bool withConfiguration = false)
    {
        // Development, where the container is validated when it is built, so a service that cannot be created shows here.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Logging.ClearProviders();
        if (withConfiguration)
        {
            builder.AddQuilt4NetRemoteConfiguration(o =>
            {
                o.Quilt4NetAddress = server.Address;
                o.ApiKey = "test-key";
                o.UsageReportInterval = TimeSpan.Zero;
            });
            builder.AddQuilt4NetLiveConfiguration(o => o.PollInterval = TimeSpan.FromMilliseconds(200));
        }

        builder.AddQuilt4NetContent(o =>
        {
            o.Quilt4NetAddress = server.Address;
            o.ApiKey = apiKey;
            o.Application = App;
            o.MaterializationWait = TimeSpan.Zero;
        });
        builder.AddQuilt4NetLiveContent(o =>
        {
            o.RetryInterval = TimeSpan.FromMilliseconds(200);
            o.ConnectTimeout = TimeSpan.FromSeconds(2);
        });
        var host = builder.Build();
        var running = new RunningHost(host);
        await host.StartAsync();
        return running;
    }

    private static Task Eventually(Func<bool> condition) => EventuallyAsync(() => Task.FromResult(condition()));

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            (DateTime.UtcNow < deadline).Should().BeTrue("the condition should have come true within 30 seconds");
            await Task.Delay(20);
        }
    }

    private sealed class RunningHost(IHost host) : IDisposable
    {
        public IServiceProvider Services => host.Services;
        public ContentDeliveryStatus Status => host.Services.GetRequiredService<IContentDeliveryService>().Status;
        public ConfigurationDeliveryStatus Configuration => host.Services.GetRequiredService<IConfigurationDeliveryService>().Status;
        public IRemoteContentCallService Remote => host.Services.GetRequiredService<IRemoteContentCallService>();

        public Task LoadAsync(Guid languageKey) => Remote.WarmCacheAsync(languageKey);
        public async Task<string> ReadAsync(Guid languageKey) => (await Remote.GetContentAsync(Key, "the default", languageKey, ContentFormat.String)).Value;

        /// <summary>Live, and loaded after the server started pushing the language.</summary>
        public bool IsLiveWith(FakeQuilt4NetServer server, Guid languageKey) =>
            Status.Delivery == ContentDelivery.Live && server.IsLoadedSincePushed(languageKey) && Remote.GetCacheStatus().Single(x => x.LanguageKey == languageKey).LastWarmUp?.Utc > server.Loads[languageKey];

        public void Dispose() => host.Dispose();
    }
}
