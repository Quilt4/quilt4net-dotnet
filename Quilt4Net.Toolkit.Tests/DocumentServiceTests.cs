using System.Collections.Concurrent;
using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Features.Documents;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// The reading half of documents: how an application asks Quilt4Net.Server for its terms, agreements and
/// other named texts, and how it checks that a text arrived as it was published.
/// </summary>
public class DocumentServiceTests
{
    private const string Content = "Allmänna villkor\n\n1. Tjänsten tillhandahålls i befintligt skick.";

    private static readonly string Toc =
        $$"""
        {
          "application": "App1",
          "name": "toc",
          "version": "3",
          "status": "Published",
          "publishedUtc": "2026-12-01T00:00:00Z",
          "language": { "key": "11111111-1111-1111-1111-111111111111", "code": "sv" },
          "isFallback": false,
          "languages": [ { "key": "00000000-0000-0000-0000-000000000000", "code": "en" }, { "key": "11111111-1111-1111-1111-111111111111", "code": "sv" } ],
          "title": "Allmänna villkor",
          "format": "text/markdown",
          "content": {{System.Text.Json.JsonSerializer.Serialize(Content)}},
          "md5": "{{DocumentChecksums.Md5(Content)}}",
          "sha256": "{{DocumentChecksums.Sha256(Content)}}",
          "addedUtc": "2026-11-30T10:00:00Z"
        }
        """;

    private const string Versions =
        """
        [
          { "version": "3", "status": "Published", "publishedUtc": "2026-12-01T00:00:00Z", "texts": [ { "language": { "key": "00000000-0000-0000-0000-000000000000", "code": "en" }, "format": "text/markdown", "md5": "a", "sha256": "b", "addedUtc": "2026-11-30T10:00:00Z" } ] },
          { "version": "2", "status": "Published", "publishedUtc": "2026-01-01T00:00:00Z", "texts": [] }
        ]
        """;

    [Fact]
    public async Task The_latest_version_is_read_in_the_language_asked_for_with_its_status_as_text()
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var sut = Build(prefix);

        var document = await sut.GetLatestAsync("toc", "sv", cancellationToken: TestContext.Current.CancellationToken);

        state.Requests.Should().ContainSingle().Which.Should().Be("/Api/Document/toc?application=App1&language=sv");
        document.Version.Should().Be("3");
        document.Status.Should().Be(DocumentStatus.Published);
        document.Language.Code.Should().Be("sv");
        document.Languages.Should().HaveCount(2);
        document.Content.Should().Be(Content);
        document.IsIntact().Should().BeTrue();
    }

    [Fact]
    public async Task No_language_asks_for_the_default_and_sends_no_language_parameter()
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var sut = Build(prefix);

        await sut.GetLatestAsync("toc", cancellationToken: TestContext.Current.CancellationToken);

        state.Requests.Should().ContainSingle().Which.Should().Be("/Api/Document/toc?application=App1");
    }

    [Fact]
    public async Task One_version_is_read_by_its_path()
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var sut = Build(prefix);

        var document = await sut.GetVersionAsync("toc", "2026-01", "en", "Other", TestContext.Current.CancellationToken);

        state.Requests.Should().ContainSingle().Which.Should().Be("/Api/Document/toc/versions/2026-01?application=Other&language=en");
        document.Should().NotBeNull();
    }

    [Fact]
    public async Task The_version_list_is_read_newest_first_as_the_server_sends_it()
    {
        using var listener = StartListener(out var prefix, out var state, Versions);
        var sut = Build(prefix);

        var versions = await sut.GetVersionsAsync("toc", cancellationToken: TestContext.Current.CancellationToken);

        state.Requests.Should().ContainSingle().Which.Should().Be("/Api/Document/toc/versions?application=App1");
        versions.Select(x => x.Version).Should().Equal("3", "2");
        versions[0].Texts.Should().ContainSingle().Which.Language.Code.Should().Be("en");
    }

    [Fact]
    public async Task The_document_list_is_read_for_the_configured_application()
    {
        using var listener = StartListener(out var prefix, out var state, """[ { "application": "App1", "name": "toc", "latestVersion": "3" } ]""");
        var sut = Build(prefix);

        var documents = await sut.GetDocumentsAsync(cancellationToken: TestContext.Current.CancellationToken);

        state.Requests.Should().ContainSingle().Which.Should().Be("/Api/Document?application=App1");
        documents.Should().ContainSingle().Which.LatestVersion.Should().Be("3");
    }

    [Theory]
    [InlineData("TOC")]
    [InlineData("terms and conditions")]
    [InlineData("../content")]
    [InlineData("")]
    public async Task A_name_the_server_can_never_hold_is_not_sent_and_is_logged(string name)
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var logs = new CapturingLoggerProvider();
        var sut = Build(prefix, logs);

        var document = await sut.GetLatestAsync(name, cancellationToken: TestContext.Current.CancellationToken);
        var versions = await sut.GetVersionsAsync(name, cancellationToken: TestContext.Current.CancellationToken);

        document.Should().BeNull();
        versions.Should().BeEmpty();
        state.Requests.Should().BeEmpty();
        logs.Entries.Should().Contain(x => x.Contains("not a valid document name"));
    }

    [Theory]
    [InlineData("3/../4")]
    [InlineData("version 3")]
    [InlineData(".3")]
    public async Task A_version_that_cannot_be_in_a_path_is_not_sent(string version)
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var sut = Build(prefix);

        var document = await sut.GetVersionAsync("toc", version, cancellationToken: TestContext.Current.CancellationToken);

        document.Should().BeNull();
        state.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Not_found_is_null_and_a_server_error_is_null_too()
    {
        using (var listener = StartListener(out var prefix, out _, "", status: 404))
        {
            (await Build(prefix).GetLatestAsync("toc", cancellationToken: TestContext.Current.CancellationToken)).Should().BeNull();
        }

        using (var listener = StartListener(out var prefix, out _, "boom", status: 500))
        {
            (await Build(prefix).GetVersionsAsync("toc", cancellationToken: TestContext.Current.CancellationToken)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_403_is_a_warning_with_the_servers_sentence_not_an_error()
    {
        using var listener = StartListener(out var prefix, out _, """{"title":"Forbidden","status":403,"detail":"'document:read' belongs to Documentation, which is switched off for this team."}""", status: 403);
        var logs = new CapturingLoggerProvider();
        var sut = Build(prefix, logs);

        var document = await sut.GetLatestAsync("toc", cancellationToken: TestContext.Current.CancellationToken);

        document.Should().BeNull();
        logs.Entries.Should().Contain(x => x.Contains("'document:read' belongs to Documentation, which is switched off for this team."));
    }

    [Fact]
    public async Task Without_an_api_key_nothing_is_requested()
    {
        using var listener = StartListener(out var prefix, out var state, Toc);
        var sut = Build(prefix, apiKey: null);

        (await sut.GetLatestAsync("toc", cancellationToken: TestContext.Current.CancellationToken)).Should().BeNull();
        (await sut.GetDocumentsAsync(cancellationToken: TestContext.Current.CancellationToken)).Should().BeEmpty();
        state.Requests.Should().BeEmpty();
    }

    [Fact]
    public void A_changed_text_is_not_intact()
    {
        var document = new DocumentDto { Content = Content, Md5 = DocumentChecksums.Md5(Content), Sha256 = DocumentChecksums.Sha256(Content) };

        document.IsIntact().Should().BeTrue();
        (document with { Content = Content + " " }).IsIntact().Should().BeFalse();
        (document with { Sha256 = DocumentChecksums.Sha256("other") }).IsIntact().Should().BeFalse();
        (document with { Md5 = DocumentChecksums.Md5("other") }).IsIntact().Should().BeFalse();
        (document with { Content = null }).IsIntact().Should().BeFalse();
    }

    [Fact]
    public void The_checksums_are_lower_case_hex_of_the_utf8_bytes()
    {
        // Known values, so a reader in any language can check its own hashing against these.
        DocumentChecksums.Md5("").Should().Be("d41d8cd98f00b204e9800998ecf8427e");
        DocumentChecksums.Sha256("").Should().Be("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        DocumentChecksums.Md5("å").Should().Be(Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData([0xC3, 0xA5])));
    }

    [Theory]
    [InlineData("toc", true)]
    [InlineData("privacy-policy", true)]
    [InlineData("dpa2", true)]
    [InlineData("Toc", false)]
    [InlineData("-toc", false)]
    [InlineData("toc-", false)]
    [InlineData("to--c", false)]
    [InlineData("to_c", false)]
    [InlineData(null, false)]
    public void Names_are_lower_case_letters_digits_and_single_hyphens(string name, bool valid)
    {
        DocumentNames.IsValidName(name).Should().Be(valid);
    }

    [Theory]
    [InlineData("3", true)]
    [InlineData("2026-01", true)]
    [InlineData("v2.1", true)]
    [InlineData("1.0.0+build_7", true)]
    [InlineData("", false)]
    [InlineData("-1", false)]
    [InlineData("3/4", false)]
    [InlineData("3 4", false)]
    public void Versions_are_free_text_that_fits_in_a_path(string version, bool valid)
    {
        DocumentNames.IsValidVersion(version).Should().Be(valid);
    }

    private static IDocumentService Build(string baseAddress, ILoggerProvider loggerProvider = null, string apiKey = "test-key")
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                if (loggerProvider != null) services.AddLogging(b => b.AddProvider(loggerProvider).SetMinimumLevel(LogLevel.Debug));
                services.AddQuilt4NetContent(null, o =>
                {
                    o.Quilt4NetAddress = baseAddress;
                    o.ApiKey = apiKey;
                    o.Application = "App1";
                    o.WarmUpEnabled = false;
                });
            })
            .Build();

        return host.Services.GetRequiredService<IDocumentService>();
    }

    private sealed class ListenerState
    {
        public ConcurrentBag<string> Requests { get; } = [];
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentBag<string> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Capturing(Entries);
        public void Dispose() { }

        private sealed class Capturing(ConcurrentBag<string> entries) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
                => entries.Add(formatter(state, exception));
        }
    }

    private static HttpListener StartListener(out string prefix, out ListenerState state, string responseBody, int status = 200)
    {
        var port = GetFreePort();
        prefix = $"http://127.0.0.1:{port}/";
        var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        var s = new ListenerState();
        state = s;

        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { return; }

                s.Requests.Add(ctx.Request.Url?.PathAndQuery ?? "");

                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                var buf = System.Text.Encoding.UTF8.GetBytes(responseBody);
                try
                {
                    await ctx.Response.OutputStream.WriteAsync(buf);
                    ctx.Response.Close();
                }
                catch { }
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
