using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Api.Tests;

/// <summary>A request and everything done for it have one id, also on a path whose requests are not logged.</summary>
[Collection("Request spans")]
public class CorrelationIdMiddlewareTests
{
    private const string RequestSpan = "Microsoft.AspNetCore.Hosting.HttpRequestIn";

    [Theory]
    [InlineData("/api/logged")]
    [InlineData("/mcp")]
    public async Task The_request_and_its_steps_have_the_callers_id(string path)
    {
        var (response, spans, seen) = await SendAsync(path, "caller-1");

        response.Headers.GetValues(CorrelationConstants.HeaderName).Should().Equal("caller-1");
        spans.Should().Contain((RequestSpan, "caller-1")).And.Contain(("query", "caller-1"));
        seen.Should().Be("caller-1", "a client that passes the id on reads it there");
    }

    [Fact]
    public async Task A_request_without_an_id_gets_one()
    {
        var (response, spans, _) = await SendAsync("/mcp", null);

        var id = response.Headers.GetValues(CorrelationConstants.HeaderName).Single();
        Guid.TryParse(id, out _).Should().BeTrue();
        spans.Should().Contain((RequestSpan, id)).And.Contain(("query", id));
    }

    [Fact]
    public async Task An_id_too_long_to_be_one_is_not_written_on_every_step()
    {
        var (response, _, _) = await SendAsync("/mcp", new string('x', 129));

        Guid.TryParse(response.Headers.GetValues(CorrelationConstants.HeaderName).Single(), out _).Should().BeTrue();
    }

    private static async Task<(HttpResponseMessage Response, IReadOnlyList<(string Name, object Id)> Spans, string Seen)> SendAsync(string path, string id)
    {
        using var source = new ActivitySource($"steps-{Guid.NewGuid()}");
        var spans = new ConcurrentQueue<(string, object)>();
        string seen = null;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddQuilt4NetLogging().AddHttpRequestLogging();
        builder.Services.AddOpenTelemetry().WithTracing(b => b.AddSource(source.Name, "Microsoft.AspNetCore"));

        await using var app = builder.Build();
        app.UseQuilt4NetLogging();
        app.Run(context =>
        {
            seen = context.RequestServices.GetRequiredService<ICorrelationIdAccessor>().Current;
            using (var step = source.StartActivity("query", ActivityKind.Client)) spans.Enqueue(("query", step?.GetTagItem(CorrelationConstants.ItemKey)));
            var request = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpActivityFeature>()?.Activity;
            spans.Enqueue((request?.OperationName, request?.GetTagItem(CorrelationConstants.ItemKey)));
            return Task.CompletedTask;
        });
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (id != null) request.Headers.TryAddWithoutValidation(CorrelationConstants.HeaderName, id);
        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);

        return (response, spans.ToArray(), seen);
    }
}
