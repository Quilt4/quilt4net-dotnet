using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// The bulk load gives the default-language text for a key that has no text in the loaded language. A caller
/// that supplies the text for that language must still reach the server, or the server never stores it.
/// </summary>
public class WarmedFallbackTests
{
    private const string App = "A";
    private const string Key = "k";
    private static readonly Guid Swedish = Guid.NewGuid();
    private static readonly Dictionary<string, string> SwedishSupplied = new() { ["Sv"] = "Hej" };

    [Fact]
    public async Task The_supplied_text_is_shown_and_sent_to_the_server()
    {
        using var server = new FakeServer { Single = _ => Answer("Hej (stored)", Swedish) };
        var remote = await BuildWarmedAsync(server);

        var first = await ReadAsync(remote, SwedishSupplied);
        await server.AskedAsync(times: 1);

        first.Value.Should().Be("Hej", "the caller handed us the text for the selected language");
        await WaitForValueAsync(remote, "Hej (stored)");
    }

    [Fact]
    public async Task A_bulk_read_shows_the_supplied_text_and_sends_it_too()
    {
        using var server = new FakeServer { Single = _ => Answer("Hej (stored)", Swedish) };
        var remote = await BuildWarmedAsync(server);

        var values = await remote.GetManyContentAsync([new ContentRequest { Key = Key, DefaultValue = "Hello", Translations = SwedishSupplied }], Swedish, ContentFormat.String, App);
        await server.AskedAsync(times: 1);

        values[Key].Should().StartWith("Hej");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Deutsch")]
    public async Task Without_text_for_the_language_the_loaded_text_answers(string suppliedLanguage)
    {
        using var server = new FakeServer { Single = _ => Answer("unexpected", Swedish) };
        var remote = await BuildWarmedAsync(server);
        var translations = suppliedLanguage == null ? null : new Dictionary<string, string> { [suppliedLanguage] = "Hallo" };

        var result = await ReadAsync(remote, translations);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        result.Value.Should().Be("Hello (stored)");
        server.Asked.Should().Be(0, "there is nothing new to tell the server");
    }

    [Fact]
    public async Task A_server_that_keeps_answering_in_another_language_is_asked_once()
    {
        using var server = new FakeServer { Single = _ => Answer("Hello (stored)", Guid.Empty) };
        var remote = await BuildWarmedAsync(server);

        await ReadAsync(remote, SwedishSupplied);
        await server.AskedAsync(times: 1);
        await WaitForValueAsync(remote, "Hello (stored)");
        for (var i = 0; i < 5; i++) await ReadAsync(remote, SwedishSupplied);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        server.Asked.Should().Be(1, "asking again on every render would flood a server that cannot store the text");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failing_server_is_left_alone_while_the_supplied_text_is_shown(bool staleWhileRevalidate)
    {
        using var server = new FakeServer { Single = _ => (500, "{}") };
        var remote = await BuildWarmedAsync(server, staleWhileRevalidate);

        await ReadAsync(remote, SwedishSupplied);
        await server.AskedAsync(times: 1);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        var held = await ReadAsync(remote, SwedishSupplied);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        held.Value.Should().Be("Hej");
        server.Asked.Should().Be(1, "the failure is held as for any other key");
    }

    private static Task<ContentResult> ReadAsync(IRemoteContentCallService remote, IReadOnlyDictionary<string, string> translations) =>
        remote.GetContentResultAsync(Key, "Hello", Swedish, ContentFormat.String, App, translations);

    private static async Task WaitForValueAsync(IRemoteContentCallService remote, string expected)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while ((await ReadAsync(remote, SwedishSupplied)).Value != expected)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"The value never became '{expected}'.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static (int, string) Answer(string value, Guid servedLanguage) =>
        (200, $$"""{"value":"{{value}}","servedLanguageKey":"{{servedLanguage}}","validTo":"{{DateTime.UtcNow.AddHours(1):o}}"}""");

    private static async Task<IRemoteContentCallService> BuildWarmedAsync(FakeServer server, bool staleWhileRevalidate = true)
    {
        // Short names: HttpListener answers 400 to a URL segment over 260 characters, and the whole request is one segment.
        var host = Host.CreateDefaultBuilder()
            .UseEnvironment("T")
            .ConfigureServices(services => services.AddQuilt4NetContent(null, o =>
            {
                o.Quilt4NetAddress = server.Address;
                o.ApiKey = "test-key";
                o.Application = App;
                o.WarmUpEnabled = false;
                o.MaterializationWait = TimeSpan.Zero;
                o.StaleWhileRevalidate = staleWhileRevalidate;
                o.FailureCacheDuration = TimeSpan.FromMinutes(1);
            }))
            .Build();

        var remote = host.Services.GetRequiredService<IRemoteContentCallService>();
        await remote.GetLanguagesAsync(forceReload: false);
        await remote.WarmCacheAsync(Swedish, App);
        return remote;
    }

    /// <summary>A server whose bulk load has only the default-language text for the key.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly SemaphoreSlim _signal = new(0);
        private int _asked;

        public FakeServer()
        {
            _listener = TestListener.Start(out var prefix);
            Address = prefix;
            _ = Task.Run(ServeAsync);
        }

        public string Address { get; }
        public required Func<string, (int Status, string Body)> Single { get; init; }
        public int Asked => Volatile.Read(ref _asked);

        public async Task AskedAsync(int times)
        {
            for (var i = 0; i < times; i++)
            {
                (await _signal.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue("the server must be asked for the key, or it never stores the supplied text");
            }
        }

        public void Dispose() => ((IDisposable)_listener).Dispose();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { return; }

                var path = ctx.Request.Url!.AbsolutePath;
                var validTo = DateTime.UtcNow.AddHours(1).ToString("o");
                var single = false;
                var (status, body) = (200, "{}");
                if (path.EndsWith("/batch", StringComparison.OrdinalIgnoreCase)) status = 404;
                else if (path.Contains("/Language/", StringComparison.OrdinalIgnoreCase)) body = $$"""{"languages":[{"key":"{{Guid.Empty}}","name":"English"},{"key":"{{Swedish}}","name":"Sv"}],"validTo":"{{validTo}}"}""";
                else if (path.Contains("/Content/all", StringComparison.OrdinalIgnoreCase)) body = $$"""{"items":[{"key":"{{Key}}","value":"Hello (stored)","servedLanguageKey":"{{Guid.Empty}}"}],"validTo":"{{validTo}}"}""";
                else
                {
                    single = true;
                    Interlocked.Increment(ref _asked);
                    (status, body) = Single(path);
                }

                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(body));
                ctx.Response.Close();
                if (single) _signal.Release();
            }
        }
    }
}
