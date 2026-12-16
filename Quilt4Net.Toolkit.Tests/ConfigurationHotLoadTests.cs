using System.Collections.Concurrent;
using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// The configuration hot-load: one call loads every value resolved for an application, so a host that
/// reads twenty toggles makes one request instead of twenty.
/// </summary>
public class ConfigurationHotLoadTests
{
    [Fact]
    public async Task Values_in_the_set_are_served_without_a_call_per_key()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "True"), ("B", "False")];
        var service = Build(prefix);

        var a = await service.GetToggleResultAsync("A", fallback: false);
        var b = await service.GetToggleResultAsync("B", fallback: true);

        a.Value.Should().BeTrue();
        b.Value.Should().BeFalse();
        a.Source.Should().Be(ConfigurationSource.Cache);
        server.ResolvedCalls.Should().Be(1);
        server.SingleKeyCalls.Should().Be(0, "both keys arrived with the hot-load");
    }

    [Fact]
    public async Task Concurrent_first_reads_share_one_hot_load()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "True")];
        server.ResolvedDelay = TimeSpan.FromMilliseconds(200);
        var service = Build(prefix);

        var reads = Enumerable.Range(0, 20).Select(_ => service.GetToggleAsync("A", fallback: false).AsTask());
        var values = await Task.WhenAll(reads);

        values.Should().AllSatisfy(x => x.Should().BeTrue());
        server.ResolvedCalls.Should().Be(1);
        server.SingleKeyCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_key_missing_from_the_set_is_still_read_by_itself()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "True")];
        var service = Build(prefix);

        await service.GetToggleAsync("A", fallback: false);
        var unknown = await service.GetToggleResultAsync("New.Toggle", fallback: true);

        unknown.Source.Should().Be(ConfigurationSource.Server);
        server.SingleKeyCalls.Should().Be(1, "the single-key read is what creates a toggle the server has not seen");
    }

    [Fact]
    public async Task A_server_without_the_endpoint_is_read_key_by_key_and_not_asked_again()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.ResolvedStatus = HttpStatusCode.NotFound;
        var service = Build(prefix);

        var a = await service.GetToggleResultAsync("A", fallback: false);
        await service.GetToggleAsync("B", fallback: false, application: "Other");

        a.Source.Should().Be(ConfigurationSource.Server);
        server.ResolvedCalls.Should().Be(1, "a 404 means the server predates the hot-load, for every application");
        server.SingleKeyCalls.Should().Be(2);
    }

    [Fact]
    public async Task A_failed_hot_load_falls_back_to_the_single_key_read()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "True")];
        server.ResolvedStatus = HttpStatusCode.InternalServerError;
        var service = Build(prefix);

        var a = await service.GetToggleResultAsync("A", fallback: false);

        a.Source.Should().Be(ConfigurationSource.Server);
        server.SingleKeyCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_failed_hot_load_is_tried_again_after_the_failure_back_off()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "False")];
        server.ResolvedStatus = HttpStatusCode.InternalServerError;
        var service = Build(prefix, o => o.FailureCacheDuration = TimeSpan.FromMilliseconds(50));

        (await service.GetToggleAsync("A", fallback: false)).Should().BeTrue("the single-key read answered while the hot-load failed");
        server.ResolvedStatus = HttpStatusCode.OK;

        await Eventually(async () => !await service.GetToggleAsync("A", fallback: true));

        server.ResolvedCalls.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task The_set_is_loaded_again_before_it_expires_and_picks_up_a_change()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "False")];
        server.Lifetime = TimeSpan.FromMilliseconds(300);
        server.ItemLifetime = TimeSpan.FromMinutes(10);
        var service = Build(prefix);

        (await service.GetToggleAsync("A", fallback: true)).Should().BeFalse();
        server.Items = [("A", "True")];

        await Eventually(async () => await service.GetToggleAsync("A", fallback: false));

        server.SingleKeyCalls.Should().Be(0, "the change arrived with the reloaded set, not through a single-key read");
    }

    [Fact]
    public async Task The_hot_load_names_application_environment_and_version()
    {
        using var listener = StartListener(out var prefix, out var server);
        var service = Build(prefix);

        await service.GetToggleAsync("A", fallback: false, application: "Shop");

        var query = server.ResolvedQueries.Should().ContainSingle().Which;
        query.Should().Contain("application=Shop").And.Contain("environment=").And.Contain("version=");
    }

    [Fact]
    public async Task The_shared_application_is_sent_as_empty()
    {
        using var listener = StartListener(out var prefix, out var server);
        var service = Build(prefix);

        await service.GetToggleAsync("A", fallback: false);

        server.ResolvedQueries.Should().ContainSingle().Which.Should().Contain("application=&");
    }

    [Fact]
    public async Task The_configured_lifetime_is_sent_in_invariant_form()
    {
        using var listener = StartListener(out var prefix, out var server);
        var service = Build(prefix, o => o.Ttl = TimeSpan.FromMinutes(30));

        await service.GetToggleAsync("A", fallback: false);

        server.ResolvedQueries.Should().ContainSingle().Which.Should().Contain("ttl=00%3A30%3A00");
    }

    [Fact]
    public async Task Switched_off_it_never_asks_for_the_set()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("A", "True")];
        var service = Build(prefix, o => o.HotLoad = false);

        await service.GetToggleAsync("A", fallback: false);

        server.ResolvedCalls.Should().Be(0);
        server.SingleKeyCalls.Should().Be(1);
    }

    [Fact]
    public async Task An_entry_past_its_own_lifetime_is_refreshed_by_itself()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.Items = [("Kill.Switch", "True")];
        server.ItemLifetime = TimeSpan.FromSeconds(-1);
        var service = Build(prefix);

        var first = await service.GetToggleResultAsync("Kill.Switch", fallback: false);

        first.Source.Should().Be(ConfigurationSource.StaleCache, "a toggle with a short lifetime of its own expires on its own schedule, not the set's");
        await WaitUntil(() => server.SingleKeyCalls == 1);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        condition().Should().BeTrue();
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(20);
        }

        (await condition()).Should().BeTrue();
    }

    private static IFeatureToggleService Build(string baseAddress, Action<RemoteConfigurationOptions> configure = null)
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddQuilt4NetRemoteConfiguration(null, o =>
                {
                    o.Quilt4NetAddress = baseAddress;
                    o.ApiKey = "test-key";
                    configure?.Invoke(o);
                });
            })
            .Build();

        return host.Services.GetRequiredService<IFeatureToggleService>();
    }

    private sealed class ServerState
    {
        private int _resolvedCalls;
        private int _singleKeyCalls;

        public volatile (string Key, string Value)[] Items = [];
        public volatile HttpStatusCode ResolvedStatus = HttpStatusCode.OK;
        public TimeSpan Lifetime = TimeSpan.FromMinutes(10);
        public TimeSpan? ItemLifetime;
        public TimeSpan ResolvedDelay = TimeSpan.Zero;
        public ConcurrentQueue<string> ResolvedQueries { get; } = new();

        public int ResolvedCalls => Volatile.Read(ref _resolvedCalls);
        public int SingleKeyCalls => Volatile.Read(ref _singleKeyCalls);
        public void CountResolved() => Interlocked.Increment(ref _resolvedCalls);
        public void CountSingleKey() => Interlocked.Increment(ref _singleKeyCalls);
    }

    private static HttpListener StartListener(out string prefix, out ServerState state)
    {
        var port = GetFreePort();
        prefix = $"http://127.0.0.1:{port}/";
        var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        var s = new ServerState();
        state = s;

        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { return; }

                _ = Task.Run(async () =>
                {
                    string body = null;
                    if (ctx.Request.Url!.AbsolutePath.EndsWith("/Api/Configuration/resolved", StringComparison.OrdinalIgnoreCase))
                    {
                        s.CountResolved();
                        s.ResolvedQueries.Enqueue(ctx.Request.Url.Query);
                        if (s.ResolvedDelay > TimeSpan.Zero) await Task.Delay(s.ResolvedDelay);
                        ctx.Response.StatusCode = (int)s.ResolvedStatus;
                        if (s.ResolvedStatus == HttpStatusCode.OK)
                        {
                            var itemValidTo = DateTime.UtcNow.Add(s.ItemLifetime ?? s.Lifetime);
                            var items = string.Join(",", s.Items.Select(i => $$"""{"key":"{{i.Key}}","value":"{{i.Value}}","validTo":"{{itemValidTo:o}}"}"""));
                            body = $$"""{"items":[{{items}}],"validTo":"{{DateTime.UtcNow.Add(s.Lifetime):o}}"}""";
                        }
                    }
                    else
                    {
                        s.CountSingleKey();
                        ctx.Response.StatusCode = 200;
                        body = $$"""{"value":"True","validTo":"{{DateTime.UtcNow.AddMinutes(10):o}}"}""";
                    }

                    try
                    {
                        if (body != null)
                        {
                            ctx.Response.ContentType = "application/json";
                            await ctx.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(body));
                        }
                        ctx.Response.Close();
                    }
                    catch
                    {
                        // The test may have finished and stopped listening.
                    }
                });
            }
        });

        return listener;
    }

    private static int GetFreePort()
    {
        using var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
