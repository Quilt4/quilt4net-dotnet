using AwesomeAssertions;
using Bunit;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Radzen;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>
/// A click handler belongs to the page that hosts the button, so the page renders after it, as it does for a
/// <c>RadzenButton</c>.
/// </summary>
public class ClickRendersHostTests : BunitContext
{
    public ClickRendersHostTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddRadzenComponents();
        Services.AddSingleton<IContentService>(new DefaultsContentService());
        Services.AddSingleton<ILanguageStateService>(new FixedLanguageStateService());
    }

    [Fact]
    public void Clicking_the_button_renders_the_page_that_hosts_it()
    {
        var cut = Render<ClickHost>();

        cut.FindAll("button").First(x => x.TextContent.Contains("Add")).Click();

        cut.Find("#count").TextContent.Should().Be("1");
    }

    [Fact]
    public void A_handler_that_captures_a_loop_variable_renders_the_page_too()
    {
        // The delegate's target is then a closure and not the page, which is where the button used to render only itself.
        var cut = Render<ClickHost>();

        cut.FindAll("button").First(x => x.TextContent.Contains("More")).Click();

        cut.Find("#count").TextContent.Should().Be("10");
    }

    [Fact]
    public void Clicking_the_split_button_renders_the_page_that_hosts_it()
    {
        var cut = Render<ClickHost>();

        cut.FindAll("button").First(x => x.TextContent.Contains("Split")).Click();

        cut.Find("#count").TextContent.Should().Be("1");
    }

    [Fact]
    public void Choosing_an_item_renders_the_page_that_hosts_it()
    {
        var cut = Render<ClickHost>();

        cut.FindAll("li").First(x => x.TextContent.Contains("Item")).Click();

        cut.Find("#chosen").TextContent.Should().Be("item-1");
    }

    private sealed class DefaultsContentService : IContentService
    {
        public Task<(string Value, bool Success)> GetContentAsync(string key, string defaultValue, Guid languageKey, ContentFormat? contentType, string application = null, IReadOnlyDictionary<string, string> translations = null) =>
            Task.FromResult((defaultValue ?? "", true));

        public Task SetContentAsync(string key, string value, Guid languageKey, ContentFormat contentType, string application = null) => Task.CompletedTask;
        public Task ClearCacheAsync() => Task.CompletedTask;
    }

    private sealed class FixedLanguageStateService : ILanguageStateService
    {
        public event EventHandler<LanguageLoadedEventArgs> LanguageLoadedEvent { add { } remove { } }
        public event EventHandler<LanguageChangedEventArgs> LanguageChangedEvent { add { } remove { } }
        public event EventHandler<DeveloperModeEventArgs> DeveloperModeEvent { add { } remove { } }
        public Language Selected { get; set; } = new() { Key = Guid.NewGuid(), Name = "English" };
        public Language[] Languages { get; set; } = [];
        public bool DeveloperMode { get; set; }
        public Task<Language[]> ReloadAsync() => Task.FromResult(Languages);
    }
}
