using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// A bulk load that fails must not become one call per key against the same slow server, and a text that is
/// held must not give way to the default.
/// </summary>
public class FailedBulkLoadTests
{
    private const string App = "App";
    private static readonly Guid Swedish = Guid.NewGuid();
    private static readonly string[] Keys = Enumerable.Range(1, 50).Select(x => $"Key.{x}").ToArray();

    [Theory]
    [InlineData("timeout")]
    [InlineData("error")]
    [InlineData("unreachable")]
    public async Task The_texts_held_are_served_and_not_read_key_by_key(string fault)
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMinutes(1));
        await host.LoadExpiredAsync();
        host.Fault = fault;
        await host.Remote.WarmCacheAsync(Swedish, App);

        var results = await host.ReadAllAsync();

        results.Should().OnlyContain(x => x.Value == "svensk text" && x.Stale);
        await host.SettleAsync();
        host.SingleCalls.Should().Be(0);
        host.BulkCalls.Should().Be(2, "the next attempt waits for the back-off");
    }

    [Fact]
    public async Task Reading_retries_the_bulk_load_once_and_everything_is_fresh_again()
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMilliseconds(1));
        await host.LoadExpiredAsync();
        host.Fault = "error";
        await host.Remote.WarmCacheAsync(Swedish, App);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        host.Fault = null;
        host.Text = "ny text";
        host.ValidFor = TimeSpan.FromMinutes(10);

        await host.ReadAllAsync();
        await host.SettleAsync();

        (await host.ReadAllAsync()).Should().OnlyContain(x => x.Value == "ny text" && !x.Stale);
        host.BulkCalls.Should().Be(3);
        host.SingleCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_first_load_that_failed_is_retried_when_something_is_read()
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMilliseconds(1)) { ValidFor = TimeSpan.FromMinutes(10), Fault = "error" };
        await host.Remote.WarmCacheAsync(Swedish, App);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        host.Fault = null;

        await host.ReadAsync(Keys[0]);
        await host.SettleAsync();

        host.BulkCalls.Should().Be(2);
        (await host.ReadAsync(Keys[1])).Value.Should().Be("svensk text");
    }

    [Fact]
    public async Task A_rejected_load_waits_as_long_as_the_server_asked()
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMilliseconds(1));
        await host.LoadExpiredAsync();
        host.Fault = "rejected";
        await host.Remote.WarmCacheAsync(Swedish, App);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        (await host.ReadAllAsync()).Should().OnlyContain(x => x.Value == "svensk text");

        await host.SettleAsync();
        host.BulkCalls.Should().Be(2);
        host.SingleCalls.Should().Be(0);
    }

    [Fact]
    public async Task When_only_the_bulk_load_keeps_failing_the_keys_are_read_one_by_one_in_the_end()
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMinutes(1));
        ((RemoteContentCallService)host.Remote).BulkOnlyLimit = TimeSpan.Zero;
        await host.LoadExpiredAsync();
        host.Fault = "error";
        await host.Remote.WarmCacheAsync(Swedish, App);

        await host.ReadAllAsync();
        await host.SettleAsync();

        host.SingleCalls.Should().Be(Keys.Length);
    }

    [Fact]
    public async Task A_server_without_the_bulk_endpoint_is_read_key_by_key_at_once()
    {
        using var host = new FakeHost();
        await host.LoadExpiredAsync();
        host.Fault = "missing";
        await host.Remote.WarmCacheAsync(Swedish, App);

        await host.ReadAllAsync();
        await host.SettleAsync();

        host.SingleCalls.Should().Be(Keys.Length);
        host.BulkCalls.Should().Be(2);
    }

    [Theory]
    [InlineData("timeout", 0)]
    [InlineData("unreachable", 0)]
    [InlineData("error", 0)]
    [InlineData("timeout", 20)]
    public async Task A_held_text_is_kept_when_a_read_that_waits_for_the_server_fails(string fault, int waitMilliseconds)
    {
        using var host = new FakeHost(o =>
        {
            o.StaleWhileRevalidate = false;
            o.MaterializationWait = TimeSpan.FromMilliseconds(waitMilliseconds);
        });
        await host.LoadExpiredAsync();
        host.Fault = fault;

        (await host.ReadAsync(Keys[0])).Value.Should().Be("svensk text");
        await host.SettleAsync();
        (await host.ReadAsync(Keys[0])).Value.Should().Be("svensk text");
    }

    [Fact]
    public async Task Reading_many_keys_does_not_wait_for_another_load_while_one_has_just_failed()
    {
        using var host = new FakeHost(o => o.FailureCacheDuration = TimeSpan.FromMinutes(1)) { Fault = "error" };
        var requests = Keys.Select(x => new ContentRequest { Key = x, DefaultValue = "default" }).ToArray();

        await host.Remote.GetManyContentAsync(requests, Swedish, ContentFormat.String, App);
        await host.Remote.GetManyContentAsync(requests, Swedish, ContentFormat.String, App);

        host.BulkCalls.Should().Be(1);
    }

    private sealed class FakeHost : HttpMessageHandler
    {
        private readonly IHost _host;
        private int _bulkCalls;
        private int _singleCalls;
        private int _open;
        private ContentOptions _options;
        private string _fault;

        public FakeHost(Action<ContentOptions> configure = null)
        {
            _host = Host.CreateDefaultBuilder()
                .UseEnvironment(Environments.Production)
                .ConfigureServices(services =>
                {
                    services.AddQuilt4NetContent(null, o =>
                    {
                        o.ApiKey = "test-key";
                        o.BatchWindow = TimeSpan.Zero;
                        o.MaterializationWait = TimeSpan.Zero;
                        _options = o;
                        configure?.Invoke(o);
                    });
                    services.AddHttpClient(RemoteContentCallService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => this);
                    services.AddLogging(x => x.ClearProviders());
                })
                .Build();
        }

        /// <summary>What goes wrong from now on. The short timeout starts here, so a busy machine does not fail the calls before it.</summary>
        public string Fault
        {
            get => _fault;
            set
            {
                if (value == "timeout") _options.HttpTimeout = TimeSpan.FromMilliseconds(100);
                _fault = value;
            }
        }

        public string Text { get; set; } = "svensk text";
        public TimeSpan ValidFor { get; set; } = TimeSpan.FromMilliseconds(1);
        public int BulkCalls => Volatile.Read(ref _bulkCalls);
        public int SingleCalls => Volatile.Read(ref _singleCalls);
        public IRemoteContentCallService Remote => _host.Services.GetRequiredService<IRemoteContentCallService>();

        /// <summary>Loads every key with a lifetime that is over when this returns.</summary>
        public async Task LoadExpiredAsync()
        {
            await Remote.WarmCacheAsync(Swedish, App);
            await Task.Delay(50);
        }

        public Task<ContentResult> ReadAsync(string key) => Remote.GetContentResultAsync(key, "default", Swedish, ContentFormat.String, App);

        public Task<ContentResult[]> ReadAllAsync() => Task.WhenAll(Keys.Select(ReadAsync));

        /// <summary>Waits until no call has been on its way for a while.</summary>
        public async Task SettleAsync()
        {
            for (var quiet = 0; quiet < 10; quiet++)
            {
                await Task.Delay(20);
                if (Volatile.Read(ref _open) > 0) quiet = -1;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bulk = request.RequestUri!.AbsolutePath.Contains("/all/");
            if (bulk) Interlocked.Increment(ref _bulkCalls);
            else Interlocked.Increment(ref _singleCalls);

            Interlocked.Increment(ref _open);
            try
            {
                switch (Fault)
                {
                    case "timeout":
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                        break;
                    case "unreachable":
                        throw new HttpRequestException("No such host.");
                    case "error":
                        return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("") };
                    case "missing" when bulk:
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    case "rejected":
                        var rejected = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("") };
                        rejected.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
                        return rejected;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }

            var validTo = DateTime.UtcNow.Add(ValidFor);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = bulk
                    ? JsonContent.Create(new { Items = Keys.Select(x => new { Key = x, Value = Text }).ToArray(), ValidTo = validTo })
                    : JsonContent.Create(new { Value = Text, ValidTo = validTo }),
            };
        }
    }
}
