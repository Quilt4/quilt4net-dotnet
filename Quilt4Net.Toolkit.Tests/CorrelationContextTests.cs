using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>One id for a piece of work that is not a request, such as a run of a background job, on its log rows, its steps and its calls.</summary>
public class CorrelationContextTests
{
    private static readonly ILogger Logger = NullLogger.Instance;

    [Fact]
    public void A_run_has_an_id_of_its_own_until_it_ends()
    {
        CorrelationContext.Current.Should().BeNull();

        using (Logger.BeginCorrelation())
        {
            Guid.TryParse(CorrelationContext.Current, out _).Should().BeTrue();
        }

        CorrelationContext.Current.Should().BeNull();
    }

    [Fact]
    public void Two_runs_have_different_ids()
    {
        string first;
        using (Logger.BeginCorrelation()) first = CorrelationContext.Current;
        using (Logger.BeginCorrelation()) CorrelationContext.Current.Should().NotBeNull().And.NotBe(first);
    }

    [Fact]
    public void A_given_id_is_used_and_the_outer_one_comes_back()
    {
        using (Logger.BeginCorrelation("outer"))
        {
            using (Logger.BeginCorrelation("inner")) CorrelationContext.Current.Should().Be("inner");
            CorrelationContext.Current.Should().Be("outer");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void An_empty_id_is_replaced(string id)
    {
        using (Logger.BeginCorrelation(id)) Guid.TryParse(CorrelationContext.Current, out _).Should().BeTrue();
    }

    [Fact]
    public void Ending_a_run_twice_does_not_disturb_the_one_after_it()
    {
        var first = Logger.BeginCorrelation("first");
        first.Dispose();
        using (Logger.BeginCorrelation("second"))
        {
            first.Dispose();
            CorrelationContext.Current.Should().Be("second");
        }
    }

    [Fact]
    public async Task It_follows_the_work_and_stays_out_of_work_beside_it()
    {
        async Task<string> RunAsync(string id)
        {
            using (Logger.BeginCorrelation(id))
            {
                await Task.Delay(10);
                return await Task.Run(() => CorrelationContext.Current);
            }
        }

        var seen = await Task.WhenAll(RunAsync("a"), RunAsync("b"), RunAsync("c"));

        seen.Should().Equal("a", "b", "c");
        CorrelationContext.Current.Should().BeNull();
    }

    [Fact]
    public void Its_log_rows_have_the_id_and_the_innermost_one_when_nested()
    {
        var rows = new List<string>();
        using var provider = Provider(services => services.AddOpenTelemetry().WithLogging(b => b.AddProcessor(new Capture<LogRecord>(x =>
            rows.Add($"{x.FormattedMessage ?? x.Body}:{x.Attributes?.SingleOrDefault(a => a.Key == CorrelationConstants.ItemKey).Value}")))), includeScopes: true);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("test");

        using (logger.BeginCorrelation("outer"))
        {
            logger.LogInformation("one");
            using (logger.BeginCorrelation("inner")) logger.LogInformation("two");
        }

        logger.LogInformation("three");

        rows.Should().Equal("one:outer", "two:inner", "three:");
    }

    [Fact]
    public void Its_steps_have_the_id()
    {
        using var source = new ActivitySource($"steps-{Guid.NewGuid()}");
        var steps = new List<string>();
        using var provider = Provider(services => services.AddOpenTelemetry().WithTracing(b => b.AddSource(source.Name).AddProcessor(new Capture<Activity>(x =>
            steps.Add($"{x.OperationName}:{x.GetTagItem(CorrelationConstants.ItemKey)}")))));
        provider.GetRequiredService<TracerProvider>();

        using (Logger.BeginCorrelation("run-1")) source.StartActivity("query", ActivityKind.Client)!.Dispose();
        source.StartActivity("outside", ActivityKind.Client)!.Dispose();

        steps.Should().Equal("query:run-1", "outside:");
    }

    [Fact]
    public void A_step_that_already_has_an_id_keeps_it()
    {
        using var source = new ActivitySource($"steps-{Guid.NewGuid()}");
        var steps = new List<object>();
        using var provider = Provider(services => services.AddOpenTelemetry().WithTracing(b => b.AddSource(source.Name).AddProcessor(new Capture<Activity>(x =>
            steps.Add(x.GetTagItem(CorrelationConstants.ItemKey))))));
        provider.GetRequiredService<TracerProvider>();

        using (Logger.BeginCorrelation("run-1"))
            source.StartActivity(ActivityKind.Client, tags: [new(CorrelationConstants.ItemKey, "its own")], name: "query")!.Dispose();

        steps.Should().Equal("its own");
    }

    [Fact]
    public async Task Its_calls_carry_the_id()
    {
        string sent = null;
        var services = new ServiceCollection();
        services.AddHttpClient("internal").AddQuilt4NetCorrelationId().ConfigurePrimaryHttpMessageHandler(() => new Answer(x =>
            sent = x.Headers.TryGetValues(CorrelationConstants.HeaderName, out var values) ? values.Single() : null));
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("internal");

        using (Logger.BeginCorrelation("run-1")) await client.GetAsync("https://internal.test/", TestContext.Current.CancellationToken);
        sent.Should().Be("run-1");

        await client.GetAsync("https://internal.test/", TestContext.Current.CancellationToken);
        sent.Should().BeNull("there is no id outside a run");
    }

    private static ServiceProvider Provider(Action<IServiceCollection> capture, bool includeScopes = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuilt4NetLogging(options: o => o.IncludeScopes = includeScopes, applicationName: "MyApp");
        capture(services);
        return services.BuildServiceProvider();
    }

    private sealed class Capture<T>(Action<T> capture) : BaseProcessor<T>
    {
        public override void OnEnd(T data) => capture(data);
    }

    private sealed class Answer(Action<HttpRequestMessage> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
