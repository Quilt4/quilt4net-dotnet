using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// The configuration usage report: a value served from the client's memory never reaches the server,
/// so the client tells it which keys it read, or the server would call them unused.
/// </summary>
public class ConfigurationUsageReportTests
{
    private static readonly TimeSpan ShortInterval = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task Reads_are_reported_in_one_batch_once_the_interval_has_passed()
    {
        using var listener = StartListener(out var prefix, out var server);
        var (_, service) = Build(prefix, o => o.UsageReportInterval = ShortInterval);

        await service.GetToggleAsync("A", fallback: false);
        await service.GetToggleAsync("B", fallback: true);
        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("A", fallback: false);
        await WaitUntil(() => !server.Reports.IsEmpty);

        var report = server.Reports.Should().ContainSingle().Which;
        report.Items.Select(x => x.Key).Should().BeEquivalentTo(["A", "B"], "one entry per key, however often it was read");
        report.Items.Should().AllSatisfy(x => x.Application.Should().Be("", "the default read is for the shared application"));
        report.Items.Single(x => x.Key == "B").DefaultValue.Should().Be("True");
        report.Environment.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Nothing_is_sent_before_the_interval()
    {
        using var listener = StartListener(out var prefix, out var server);
        var (_, service) = Build(prefix, o => o.UsageReportInterval = TimeSpan.FromMinutes(10));

        await service.GetToggleAsync("A", fallback: false);
        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        server.UsageCalls.Should().Be(0);
    }

    [Fact]
    public async Task Pending_reads_are_sent_when_the_host_stops()
    {
        using var listener = StartListener(out var prefix, out var server);
        var (host, service) = Build(prefix, o => o.UsageReportInterval = TimeSpan.FromMinutes(10));
        await host.StartAsync(TestContext.Current.CancellationToken);

        await service.GetToggleAsync("Short.Lived", fallback: false);
        await host.StopAsync(TestContext.Current.CancellationToken);

        server.Reports.Should().ContainSingle().Which.Items.Should().ContainSingle(x => x.Key == "Short.Lived",
            "a process shorter than the interval must still be reported, or a console tool's toggles all look unused");
    }

    [Fact]
    public async Task A_report_the_server_did_not_take_is_sent_again()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.UsageStatus = HttpStatusCode.InternalServerError;
        var (_, service) = Build(prefix, o => o.UsageReportInterval = ShortInterval);

        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("B", fallback: false);
        await WaitUntil(() => server.UsageCalls == 1);

        server.UsageStatus = HttpStatusCode.Accepted;
        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("C", fallback: false);
        await WaitUntil(() => !server.Reports.IsEmpty);

        server.Reports.SelectMany(x => x.Items).Select(x => x.Key).Should().Contain(["A", "B"], "the failed batch is kept, not dropped");
    }

    [Fact]
    public async Task A_server_without_the_endpoint_is_not_asked_again()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.UsageStatus = HttpStatusCode.NotFound;
        var (_, service) = Build(prefix, o => o.UsageReportInterval = ShortInterval);

        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("A", fallback: false);
        await WaitUntil(() => server.UsageCalls == 1);

        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(ShortInterval * 2, TestContext.Current.CancellationToken);
        await service.GetToggleAsync("A", fallback: false);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        server.UsageCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_zero_interval_switches_it_off()
    {
        using var listener = StartListener(out var prefix, out var server);
        var (host, service) = Build(prefix, o => o.UsageReportInterval = TimeSpan.Zero);
        await host.StartAsync(TestContext.Current.CancellationToken);

        await service.GetToggleAsync("A", fallback: false);
        await host.StopAsync(TestContext.Current.CancellationToken);

        server.UsageCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_hot_loaded_value_is_reported_although_the_server_never_saw_the_read()
    {
        using var listener = StartListener(out var prefix, out var server);
        server.HotLoadItems = [("A", "True")];
        var (host, service) = Build(prefix, o => o.UsageReportInterval = TimeSpan.FromMinutes(10));
        await host.StartAsync(TestContext.Current.CancellationToken);

        await service.GetToggleAsync("A", fallback: false);
        await host.StopAsync(TestContext.Current.CancellationToken);

        server.SingleKeyCalls.Should().Be(0);
        server.Reports.SelectMany(x => x.Items).Should().ContainSingle(x => x.Key == "A");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        condition().Should().BeTrue();
    }

    private static (IHost Host, IFeatureToggleService Service) Build(string baseAddress, Action<RemoteConfigurationOptions> configure)
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddQuilt4NetRemoteConfiguration(null, o =>
                {
                    o.Quilt4NetAddress = baseAddress;
                    o.ApiKey = "test-key";
                    configure(o);
                });
            })
            .Build();

        return (host, host.Services.GetRequiredService<IFeatureToggleService>());
    }

    private sealed class ServerState
    {
        private int _usageCalls;
        private int _singleKeyCalls;

        public volatile HttpStatusCode UsageStatus = HttpStatusCode.Accepted;
        public volatile (string Key, string Value)[] HotLoadItems;
        public ConcurrentQueue<ConfigurationUsageReport> Reports { get; } = new();

        public int UsageCalls => Volatile.Read(ref _usageCalls);
        public int SingleKeyCalls => Volatile.Read(ref _singleKeyCalls);
        public void CountUsage() => Interlocked.Increment(ref _usageCalls);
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
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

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
                    var path = ctx.Request.Url!.AbsolutePath;
                    if (path.EndsWith("/Api/Configuration/usage", StringComparison.OrdinalIgnoreCase))
                    {
                        s.CountUsage();
                        var report = await JsonSerializer.DeserializeAsync<ConfigurationUsageReport>(ctx.Request.InputStream, json);
                        ctx.Response.StatusCode = (int)s.UsageStatus;
                        if (s.UsageStatus == HttpStatusCode.Accepted)
                        {
                            s.Reports.Enqueue(report);
                            body = $$"""{"recorded":{{report.Items.Length}},"unknown":0}""";
                        }
                    }
                    else if (path.EndsWith("/Api/Configuration/resolved", StringComparison.OrdinalIgnoreCase))
                    {
                        var items = s.HotLoadItems;
                        ctx.Response.StatusCode = items == null ? 404 : 200;
                        if (items != null)
                        {
                            var validTo = DateTime.UtcNow.AddMinutes(10);
                            var entries = string.Join(",", items.Select(i => $$"""{"key":"{{i.Key}}","value":"{{i.Value}}","validTo":"{{validTo:o}}"}"""));
                            body = $$"""{"items":[{{entries}}],"validTo":"{{validTo:o}}"}""";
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
