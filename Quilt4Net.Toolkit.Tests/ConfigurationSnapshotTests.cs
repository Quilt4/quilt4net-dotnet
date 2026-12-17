using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// What a pushed set does to the values in memory: it takes effect at once, the value the server read
/// last wins whatever order answers arrive in, and the status says how changes reach the host.
/// </summary>
public class ConfigurationSnapshotTests
{
    private static readonly DateTime ServerTime = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_pushed_set_is_served_at_once_and_without_a_call()
    {
        var host = new TestHost();

        host.Store.Apply(Snapshot(ServerTime, ("A", "True")));
        var a = await host.Toggles.GetToggleResultAsync("A", fallback: false);

        a.Value.Should().BeTrue();
        a.Source.Should().Be(ConfigurationSource.Cache);
        host.Server.Calls.Should().BeEmpty("the set arrived before the first read, so there is nothing left to load");
    }

    [Fact]
    public async Task A_later_set_replaces_the_value_even_when_its_lifetime_is_shorter()
    {
        var host = new TestHost();
        host.Store.Apply(Snapshot(ServerTime, TimeSpan.FromMinutes(10), ("A", "True")));

        host.Store.Apply(Snapshot(ServerTime.AddSeconds(1), TimeSpan.FromSeconds(30), ("A", "False")));

        (await host.Toggles.GetToggleAsync("A", fallback: true)).Should().BeFalse();
    }

    [Fact]
    public async Task A_set_read_earlier_does_not_undo_a_later_one_that_arrived_first()
    {
        var host = new TestHost();
        host.Store.Apply(Snapshot(ServerTime.AddSeconds(5), ("A", "True")));

        host.Store.Apply(Snapshot(ServerTime, ("A", "False")));

        (await host.Toggles.GetToggleAsync("A", fallback: false)).Should().BeTrue();
    }

    [Fact]
    public async Task A_key_that_left_the_set_is_read_by_itself_again()
    {
        var host = new TestHost();
        host.Store.Apply(Snapshot(ServerTime, ("A", "True"), ("B", "True")));

        host.Store.Apply(Snapshot(ServerTime.AddSeconds(1), ("B", "True")));
        await host.Toggles.GetToggleAsync("B", fallback: false);
        host.Server.Calls.Should().BeEmpty();
        await host.Toggles.GetToggleAsync("A", fallback: false);

        host.Server.Calls.Should().ContainSingle("the entry was deleted on the server, so the next read asks for it");
    }

    [Fact]
    public async Task A_key_read_after_the_set_was_resolved_is_kept()
    {
        var host = new TestHost();
        host.Server.ResolvedUtc = ServerTime.AddSeconds(5);
        host.Store.Apply(Snapshot(ServerTime, ("B", "True")));
        (await host.Toggles.GetToggleAsync("New", fallback: true)).Should().BeTrue();

        host.Store.Apply(Snapshot(ServerTime.AddSeconds(1), ("B", "True")));
        await host.Toggles.GetToggleAsync("New", fallback: true);

        host.Server.Calls.Should().ContainSingle("a set resolved before the key was created says nothing about it");
    }

    [Fact]
    public async Task While_live_a_value_past_its_lifetime_is_served_without_a_call()
    {
        var host = new TestHost();
        host.Store.Apply(Snapshot(ServerTime, TimeSpan.FromSeconds(-1), ("A", "True")));
        host.Delivery.Use(ConfigurationDelivery.Live);

        var live = await host.Toggles.GetToggleResultAsync("A", fallback: false);

        live.Value.Should().BeTrue();
        live.Source.Should().Be(ConfigurationSource.Cache);
        host.Server.Calls.Should().BeEmpty();

        host.Delivery.Use(ConfigurationDelivery.Polling);
        var polling = await host.Toggles.GetToggleResultAsync("A", fallback: false);

        polling.Source.Should().Be(ConfigurationSource.StaleCache, "nothing keeps the value right once the connection is down");
    }

    [Fact]
    public async Task A_failed_read_does_not_replace_a_value_pushed_while_it_was_on_its_way()
    {
        var host = new TestHost();
        host.Store.Apply(Snapshot(ServerTime));
        host.Server.Status = HttpStatusCode.InternalServerError;
        host.Server.BeforeAnswer = () => host.Store.Apply(Snapshot(ServerTime.AddSeconds(1), ("A", "True")));

        await host.Toggles.GetToggleAsync("A", fallback: false);

        (await host.Toggles.GetToggleAsync("A", fallback: false)).Should().BeTrue();
    }

    [Fact]
    public async Task An_application_read_for_the_first_time_joins_the_subscription()
    {
        var host = new TestHost();
        var raised = 0;
        host.Store.SubscriptionChanged += (_, _) => raised++;
        host.Store.Subscription.Applications.Should().Equal([""], "a read names no application unless it says so");

        await host.Toggles.GetToggleAsync("A", application: "Shop");
        await host.Toggles.GetToggleAsync("B", application: "Shop");

        host.Store.Subscription.Applications.Should().BeEquivalentTo("", "Shop");
        raised.Should().Be(1);
    }

    [Fact]
    public async Task A_reload_says_what_the_server_answered()
    {
        var host = new TestHost { Server = { Status = HttpStatusCode.Unauthorized } };
        (await host.Store.ReloadAsync(TestContext.Current.CancellationToken)).Should().Be("Quilt4Net answered 401 Unauthorized.");

        host.Server.Status = HttpStatusCode.OK;
        (await host.Store.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task A_change_made_by_this_host_takes_effect_on_it_at_once()
    {
        var host = new TestHost();
        host.Server.Items = [("A", "False")];
        (await host.Toggles.GetToggleAsync("A", fallback: true)).Should().BeFalse();

        host.Server.Items = [("A", "True")];
        host.Server.ResolvedUtc = ServerTime.AddSeconds(1);
        await host.Configuration.SetAsync("A", null, "Production", null, "True");

        (await host.Toggles.GetToggleAsync("A", fallback: false)).Should().BeTrue();
    }

    [Fact]
    public void Values_changed_is_raised_only_for_a_set_that_differs()
    {
        var host = new TestHost();
        var raised = 0;
        host.Delivery.ValuesChanged += (_, _) => raised++;

        host.Store.Apply(Snapshot(ServerTime, ("A", "True")));
        host.Store.Apply(Snapshot(ServerTime.AddSeconds(1), ("A", "True")));
        raised.Should().Be(1);

        host.Store.Apply(Snapshot(ServerTime.AddSeconds(2), ("A", "False")));
        host.Store.Apply(Snapshot(ServerTime.AddSeconds(3)));
        raised.Should().Be(3, "a changed value and a deleted key are both changes");
        host.Delivery.Status.LastReceivedUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("test-key", ConfigurationDelivery.OnRead)]
    [InlineData(null, ConfigurationDelivery.NoApiKey)]
    public void Without_a_live_connection_the_status_says_how_values_are_read(string apiKey, ConfigurationDelivery expected)
    {
        var host = new TestHost(apiKey);

        host.Services.GetRequiredService<IConfigurationDeliveryService>().Status.Delivery.Should().Be(expected);
    }

    private static ConfigurationSnapshot Snapshot(DateTime resolvedUtc, params (string Key, string Value)[] items) =>
        Snapshot(resolvedUtc, TimeSpan.FromMinutes(10), items);

    private static ConfigurationSnapshot Snapshot(DateTime resolvedUtc, TimeSpan lifetime, params (string Key, string Value)[] items)
    {
        var validTo = DateTime.UtcNow.Add(lifetime);
        return new ConfigurationSnapshot
        {
            Application = string.Empty,
            Configuration = new GetResolvedConfigurationResponse
            {
                Items = items.Select(x => new ResolvedConfigurationItem { Key = x.Key, Value = x.Value, ValidTo = validTo }).ToArray(),
                ValidTo = DateTime.UtcNow.AddMinutes(10),
                ResolvedUtc = resolvedUtc
            }
        };
    }

    private sealed class TestHost
    {
        public TestHost(string apiKey = "test-key")
        {
            Services = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddQuilt4NetRemoteConfiguration(null, o =>
                    {
                        o.Quilt4NetAddress = "http://quilt4net.test/";
                        o.ApiKey = apiKey;
                        o.UsageReportInterval = TimeSpan.Zero;
                    });
                    services.AddHttpClient(RemoteConfigCallService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Server);
                })
                .Build()
                .Services;
        }

        public IServiceProvider Services { get; }
        public FakeServer Server { get; } = new();
        public IConfigurationStore Store => Services.GetRequiredService<IConfigurationStore>();
        public ConfigurationDeliveryService Delivery => Services.GetRequiredService<ConfigurationDeliveryService>();
        public IFeatureToggleService Toggles => Services.GetRequiredService<IFeatureToggleService>();
        public IRemoteConfigurationService Configuration => Services.GetRequiredService<IRemoteConfigurationService>();
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public (string Key, string Value)[] Items { get; set; } = [];
        public DateTime ResolvedUtc { get; set; } = ServerTime;
        public Action BeforeAnswer { get; set; }
        public ConcurrentQueue<string> Calls { get; } = new();

        protected override void Dispose(bool disposing)
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
            BeforeAnswer?.Invoke();

            var validTo = DateTime.UtcNow.AddMinutes(10);
            object body = request.RequestUri.AbsolutePath.EndsWith("/resolved", StringComparison.Ordinal)
                ? Snapshot(ResolvedUtc, Items).Configuration
                : new FeatureToggleResponse { Value = "True", ValidTo = validTo, ResolvedUtc = ResolvedUtc };
            return Task.FromResult(new HttpResponseMessage(Status) { Content = JsonContent.Create(body) });
        }
    }
}
