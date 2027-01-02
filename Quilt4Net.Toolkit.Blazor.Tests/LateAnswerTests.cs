using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Radzen;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>
/// The server answers after the page has stopped waiting. The page then shows the stored text on its own, and
/// its default never replaces that text. The real client runs against a server that behaves like ours.
/// </summary>
public class LateAnswerTests : BunitContext
{
    private const string Key = "page.intro";
    private readonly FakeServer _server = new();

    public LateAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule(_ => true).Setup<string>("getInnerHtml", _ => true).SetResult("<p>From the page</p>");

        Services.AddSingleton<IHostEnvironment>(Mock.Of<IHostEnvironment>(x => x.EnvironmentName == "Development"));
        Services.AddQuilt4NetContent(null, o =>
        {
            o.ApiKey = "test-key";
            o.Application = "App";
            o.MaterializationWait = TimeSpan.FromMilliseconds(20);
            o.BatchWindow = TimeSpan.Zero;
        });
        Services.AddHttpClient("Quilt4Net.Content").ConfigurePrimaryHttpMessageHandler(() => _server);
        Services.AddScoped<ContentChangeNotifier>();
        Services.AddSingleton(Mock.Of<ILanguageStateService>(x => x.Selected == new Language { Name = "Default", Key = Guid.Empty } && x.WhenSettledAsync() == Task.CompletedTask));
        Services.AddSingleton(Mock.Of<IEditContentService>());
        Services.AddSingleton<IContentSourceService>(new ContentSourceService());
        Services.AddScoped<DialogService>();
        Services.AddLogging(x => x.ClearProviders());
    }

    [Fact]
    public void A_text_that_arrives_late_replaces_the_default_on_an_open_page()
    {
        _server.Texts[Key] = "Stored";
        _server.Hold();

        var cut = Render<Quilt4RadzenLabel>(p => p.Add(x => x.TextKey, Key).Add(x => x.DefaultText, "Default"));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Default"));
        _server.Release();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Stored").And.NotContain("Default"));
    }

    [Fact]
    public void A_slow_answer_does_not_make_the_page_overwrite_the_stored_text()
    {
        _server.Texts[Key] = "<p>Edited by somebody</p>";
        _server.Hold();

        var cut = RenderContent();
        cut.WaitForAssertion(() => cut.Find("span").InnerHtml.Should().Contain("From the page"));
        _server.Writes.Should().Be(0, "nobody knows yet whether the key has a text");
        _server.Release();

        cut.WaitForAssertion(() => cut.Find("span").InnerHtml.Should().Contain("Edited by somebody"));
        _server.Texts[Key].Should().Be("<p>Edited by somebody</p>");
        _server.Writes.Should().Be(0);
    }

    [Fact]
    public void A_text_stored_after_the_page_read_it_as_empty_is_shown_and_kept()
    {
        _server.Answered = () =>
        {
            _server.Texts.TryAdd(Key, "<p>Edited by somebody</p>");
        };

        var cut = RenderContent();

        cut.WaitForAssertion(() => cut.Find("span").InnerHtml.Should().Contain("Edited by somebody"));
        _server.Texts[Key].Should().Be("<p>Edited by somebody</p>");
    }

    [Fact]
    public void A_key_the_server_has_never_seen_is_registered_with_the_text_of_the_page()
    {
        var cut = RenderContent();

        cut.WaitForAssertion(() => _server.Texts.Should().Contain(Key, "<p>From the page</p>"));
        cut.Find("span").InnerHtml.Should().Contain("From the page");
    }

    [Fact]
    public void Many_late_texts_redraw_a_component_once()
    {
        var keys = Enumerable.Range(1, 30).Select(x => $"key.{x}").ToArray();
        foreach (var key in keys) _server.Texts[key] = "Stored";
        _server.Hold();

        var cut = Render<ManyTexts>(p => p.Add(x => x.Keys, keys));
        cut.WaitForAssertion(() => cut.Instance.Loads.Should().Be(1));
        cut.WaitForAssertion(() => _server.Waiting.Should().Be(keys.Length));
        _server.Release();

        cut.WaitForAssertion(() => cut.Instance.Texts.Should().OnlyContain(x => x == "Stored"));
        cut.Instance.Loads.Should().BeLessThan(5);
    }

    [Fact]
    public async Task A_late_answer_that_says_the_same_tells_nobody()
    {
        _server.Texts[Key] = "Default";
        _server.Hold();
        var told = 0;
        Services.GetRequiredService<IContentDeliveryService>().ContentChanged += (_, _) => Interlocked.Increment(ref told);

        await Services.GetRequiredService<IContentService>().GetContentAsync(Key, "Default", Guid.Empty, ContentFormat.String);
        _server.Release();
        await Task.Delay(300, Xunit.TestContext.Current.CancellationToken);

        told.Should().Be(0);
    }

    private IRenderedComponent<Quilt4Content> RenderContent() => Render<Quilt4Content>(p => p.Add(x => x.Key, Key).AddChildContent("<p>From the page</p>"));

    public class ManyTexts : ContentComponentBase
    {
        [Inject] private IContentService Content { get; set; }

        [Parameter] public string[] Keys { get; set; }

        public int Loads { get; private set; }
        public string[] Texts { get; private set; } = [];

        protected override IEnumerable<string> ContentKeys => Keys;

        protected override async Task LoadContentAsync()
        {
            Texts = await Task.WhenAll(Keys.Select(async x => (await Content.GetContentAsync(x, "Default", Guid.Empty, ContentFormat.String)).Value));
            Loads++;
        }
    }

    /// <summary>A read stores the default it carries when there is no text. A write replaces the text.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private TaskCompletionSource _gate;
        private int _waiting;
        private int _writes;

        public ConcurrentDictionary<string, string> Texts { get; } = new();
        public Action Answered { get; set; }
        public int Waiting => Volatile.Read(ref _waiting);
        public int Writes => Volatile.Read(ref _writes);

        public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _gate.SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                var write = await request.Content!.ReadFromJsonAsync<SetContentRequest>(cancellationToken);
                Texts[write!.Key] = write.Value;
                Interlocked.Increment(ref _writes);
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            var payload = WebUtility.UrlDecode(request.RequestUri!.AbsolutePath.Split('/')[^1]);
            var read = JsonSerializer.Deserialize<GetContentRequest>(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            Interlocked.Increment(ref _waiting);
            if (_gate != null) await _gate.Task.WaitAsync(cancellationToken);

            if (read!.ContentFormat != null) Texts.TryAdd(read.Key, read.DefaultValue);
            var answer = new { Value = Texts.GetValueOrDefault(read.Key) ?? read.DefaultValue, ValidTo = DateTime.UtcNow.AddMinutes(10), ResolvedUtc = DateTime.UtcNow };
            Answered?.Invoke();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer) };
        }
    }
}
