using System.Net;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content.Pages;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>A page that does not exist is told apart from one that could not be fetched.</summary>
public class ContentPageReaderTests
{
    [Fact]
    public async Task A_page_is_found()
    {
        var reader = Reader((_, _) => Answer(HttpStatusCode.OK, """{"slug":"manual","title":"Manual"}"""));

        var result = await reader.ReadBySlugAsync("manual", Guid.Empty);

        result.Status.Should().Be(ContentPageStatus.Found);
        result.Page.Title.Should().Be("Manual");
        (await reader.GetBySlugAsync("manual", Guid.Empty)).Title.Should().Be("Manual");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ContentPageStatus.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized, ContentPageStatus.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, ContentPageStatus.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, ContentPageStatus.Unavailable)]
    public async Task The_answer_decides_why_there_is_no_page(HttpStatusCode answer, ContentPageStatus expected)
    {
        var reader = Reader((_, _) => Answer(answer, ""));

        var result = await reader.ReadBySlugAsync("manual", Guid.Empty);

        result.Should().Be(new ContentPageResult { Status = expected });
        (await reader.GetBySlugAsync("manual", Guid.Empty)).Should().BeNull();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("<html>")]
    public async Task An_answer_that_is_no_page_is_unavailable(string body)
    {
        var result = await Reader((_, _) => Answer(HttpStatusCode.OK, body)).ReadBySlugAsync("manual", Guid.Empty);

        result.Status.Should().Be(ContentPageStatus.Unavailable);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_unavailable()
    {
        var result = await Reader((_, _) => throw new HttpRequestException("No such host.")).ReadBySlugAsync("manual", Guid.Empty);

        result.Status.Should().Be(ContentPageStatus.Unavailable);
    }

    [Fact]
    public async Task A_server_that_is_too_slow_is_unavailable()
    {
        var reader = Reader(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        }, timeout: TimeSpan.FromMilliseconds(20));

        (await reader.ReadBySlugAsync("manual", Guid.Empty)).Status.Should().Be(ContentPageStatus.Unavailable);
    }

    [Fact]
    public async Task Without_an_api_key_the_page_is_unavailable_and_nothing_is_sent()
    {
        var reader = Reader((_, _) => throw new InvalidOperationException("Nothing should be sent."), apiKey: null);

        (await reader.ReadBySlugAsync("manual", Guid.Empty)).Status.Should().Be(ContentPageStatus.Unavailable);
    }

    [Fact]
    public async Task No_slug_is_not_found()
    {
        (await Reader((_, _) => Answer(HttpStatusCode.OK, "{}")).ReadBySlugAsync(" ", Guid.Empty)).Status.Should().Be(ContentPageStatus.NotFound);
    }

    [Theory]
    [InlineData("error")]
    [InlineData("unreachable")]
    [InlineData("slow")]
    public async Task A_slug_with_line_breaks_cannot_write_a_log_line_of_its_own(string fault)
    {
        var logger = new RecordingLogger();
        var reader = Reader(async (_, token) =>
        {
            if (fault == "unreachable") throw new HttpRequestException("No such host.");
            if (fault == "slow") await Task.Delay(Timeout.Infinite, token);
            return await Answer(HttpStatusCode.InternalServerError, "");
        }, timeout: TimeSpan.FromMilliseconds(fault == "slow" ? 20 : 5000), logger: logger);

        await reader.ReadBySlugAsync("manual\r\nfaked entry", Guid.Empty);

        logger.Messages.Should().ContainSingle().Which.Should().Contain("manualfaked entry").And.NotContainAny("\r", "\n");
    }

    [Fact]
    public async Task A_reader_that_only_knows_the_old_method_answers_both()
    {
        IContentPageReader reader = new OldReader();

        (await reader.ReadBySlugAsync("manual", Guid.Empty)).Status.Should().Be(ContentPageStatus.Found);
        (await reader.ReadBySlugAsync("other", Guid.Empty)).Status.Should().Be(ContentPageStatus.NotFound);
    }

    private static IContentPageReader Reader(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, string apiKey = "key", TimeSpan? timeout = null, ILogger<RemoteContentPageReader> logger = null)
    {
        var options = new ContentOptions { ApiKey = apiKey, Application = "app", HttpTimeout = timeout ?? TimeSpan.FromSeconds(5) };
        return new RemoteContentPageReader(new EnvironmentName { Name = "Test" }, Options.Create(options), new Factory(send), logger ?? NullLogger<RemoteContentPageReader>.Instance);
    }

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string body)
        => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private sealed class Factory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(send)) { BaseAddress = new Uri("https://localhost/") };
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class RecordingLogger : ILogger<RemoteContentPageReader>
    {
        public List<string> Messages { get; } = [];
        public IDisposable BeginScope<TState>(TState state) => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class OldReader : IContentPageReader
    {
        public Task<ContentPageDto> GetBySlugAsync(string slug, Guid languageKey, string application = null)
            => Task.FromResult(slug == "manual" ? new ContentPageDto { Slug = slug } : null);

        public Task<IReadOnlyList<ContentMenuItemDto>> GetTreeAsync(Guid languageKey, string application = null)
            => Task.FromResult<IReadOnlyList<ContentMenuItemDto>>([]);
    }
}
