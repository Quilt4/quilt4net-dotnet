using System.Collections.Concurrent;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Radzen;
using Radzen.Blazor;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>An open page shows a text changed on Quilt4Net without being loaded again.</summary>
public class ContentFollowsChangesTests : BunitContext
{
    private const string Key = "the.key";
    private static readonly Guid Swedish = Guid.NewGuid();

    private readonly FakeContent _content = new();
    private readonly FakeDelivery _delivery = new();
    private readonly FakeLanguages _languages = new() { Selected = new Language { Key = Swedish, Name = "Swedish" } };

    public ContentFollowsChangesTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddRadzenComponents();
        Services.AddSingleton<IContentService>(_content);
        Services.AddSingleton<IContentDeliveryService>(_delivery);
        Services.AddSingleton<ILanguageStateService>(_languages);
        Services.AddSingleton<IEditContentService>(new EditContentService());
        Services.AddSingleton<IContentSourceService>(new ContentSourceService());
        Services.AddScoped<ContentChangeNotifier>();
    }

    public static TheoryData<Type, string> Components => new()
    {
        { typeof(Quilt4Button), nameof(Quilt4Button.TextKey) },
        { typeof(Quilt4Button), nameof(Quilt4Button.TooltipKey) },
        { typeof(Quilt4Content), nameof(Quilt4Content.Key) },
        { typeof(Quilt4PageTitle), nameof(Quilt4PageTitle.Key) },
        { typeof(Quilt4RadzenAlert), nameof(Quilt4RadzenAlert.TextKey) },
        { typeof(Quilt4RadzenAlert), nameof(Quilt4RadzenAlert.TitleKey) },
        { typeof(Quilt4RadzenDataGrid<string>), nameof(Quilt4RadzenDataGrid<string>.EmptyTextKey) },
        { typeof(Quilt4RadzenDataGridColumn<string>), nameof(Quilt4RadzenDataGridColumn<string>.TitleKey) },
        { typeof(Quilt4RadzenDropDown<string>), nameof(Quilt4RadzenDropDown<string>.PlaceholderKey) },
        { typeof(Quilt4RadzenLabel), nameof(Quilt4RadzenLabel.TextKey) },
        { typeof(Quilt4RadzenNumeric<int?>), nameof(Quilt4RadzenNumeric<int?>.PlaceholderKey) },
        { typeof(Quilt4RadzenPanelMenuItem), nameof(Quilt4RadzenPanelMenuItem.TextKey) },
        { typeof(Quilt4RadzenTabsItem), nameof(Quilt4RadzenTabsItem.TextKey) },
        { typeof(Quilt4RadzenTextArea), nameof(Quilt4RadzenTextArea.PlaceholderKey) },
        { typeof(Quilt4RadzenTextBox), nameof(Quilt4RadzenTextBox.PlaceholderKey) },
        { typeof(Quilt4Raw), nameof(Quilt4Raw.Key) },
        { typeof(Quilt4Span), nameof(Quilt4Span.Key) },
        { typeof(Quilt4SplitButton), nameof(Quilt4SplitButton.TextKey) },
        { typeof(Quilt4SplitButton), nameof(Quilt4SplitButton.Items) },
        { typeof(Quilt4Text), nameof(Quilt4Text.Key) },
        { typeof(Quilt4Tooltip), nameof(Quilt4Tooltip.TooltipKey) },
    };

    [Theory]
    [MemberData(nameof(Components))]
    public void A_changed_key_is_shown_at_once(Type component, string keyParameter)
    {
        _content.Texts[Key] = "Gammal";
        var cut = Render(Page(component, keyParameter));
        cut.WaitForAssertion(() => Shown(cut, component).Should().Contain("Gammal"));

        _content.Texts[Key] = "Ny";
        _delivery.Change(Swedish, Key);

        cut.WaitForAssertion(() => Shown(cut, component).Should().Contain("Ny").And.NotContain("Gammal"));
    }

    [Theory]
    [MemberData(nameof(Components))]
    public void A_language_switch_shows_the_other_text(Type component, string keyParameter)
    {
        _content.Texts[Key] = "Gammal";
        var cut = Render(Page(component, keyParameter));

        _content.Texts[Key] = "Ny";
        _languages.RaiseLanguageChanged();

        cut.WaitForAssertion(() => Shown(cut, component).Should().Contain("Ny").And.NotContain("Gammal"));
    }

    [Theory]
    [MemberData(nameof(Components))]
    public async Task A_component_taken_off_the_page_stops_listening(Type component, string keyParameter)
    {
        _content.Texts[Key] = "Gammal";
        Render(Page(component, keyParameter));
        await DisposeComponentsAsync();
        _content.Reads.Clear();

        _delivery.Change(Swedish, Key);
        _languages.RaiseLanguageChanged();

        _content.Reads.Should().BeEmpty();
        _languages.Listeners.Should().Be(0);
    }

    [Fact]
    public void Another_key_or_language_is_not_read_again()
    {
        Render(Page(typeof(Quilt4Text), nameof(Quilt4Text.Key)));
        _content.Reads.Clear();

        _delivery.Change(Swedish, "another.key");
        _delivery.Change(Guid.NewGuid(), Key);

        _content.Reads.Should().BeEmpty();
    }

    [Fact]
    public void A_host_without_the_delivery_service_still_renders()
    {
        using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IContentService>(_content);
        context.Services.AddSingleton<ILanguageStateService>(_languages);
        _content.Texts[Key] = "Text";

        context.Render<Quilt4RadzenLabel>(x => x.Add(p => p.TextKey, Key)).Markup.Should().Contain("Text");
    }

    [Fact]
    public void The_notifier_lets_go_of_the_application_wide_service_with_its_circuit()
    {
        using (var scope = Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ContentChangeNotifier>();
            _delivery.Listeners.Should().Be(1);
        }

        _delivery.Listeners.Should().Be(0);
    }

    private static string Shown(IRenderedComponent<IComponent> cut, Type component) =>
        component == typeof(Quilt4PageTitle) ? cut.FindComponent<Quilt4PageTitle>().Instance.Title : cut.Markup;

    private static RenderFragment Page(Type component, string keyParameter)
    {
        RenderFragment content = builder =>
        {
            builder.OpenComponent(0, component);
            if (keyParameter == nameof(Quilt4SplitButton.Items)) builder.AddAttribute(1, keyParameter, new[] { new Quilt4SplitButtonItem { TextKey = Key } });
            else builder.AddAttribute(1, keyParameter, Key);
            if (component == typeof(Quilt4RadzenDataGrid<string>)) builder.AddAttribute(2, "Data", Array.Empty<string>());
            if (component == typeof(Quilt4RadzenDataGridColumn<string>)) builder.AddAttribute(2, "Property", "Length");
            builder.CloseComponent();
        };

        if (component == typeof(Quilt4RadzenDataGridColumn<string>)) return Within<RadzenDataGrid<string>>("Columns", content);
        if (component == typeof(Quilt4RadzenTabsItem)) return Within<RadzenTabs>("Tabs", content);
        if (component == typeof(Quilt4RadzenPanelMenuItem)) return Within<RadzenPanelMenu>("ChildContent", content);
        return content;
    }

    private static RenderFragment Within<TParent>(string parameter, RenderFragment content) where TParent : IComponent => builder =>
    {
        builder.OpenComponent<TParent>(0);
        builder.AddAttribute(1, parameter, content);
        builder.CloseComponent();
    };

    private sealed class FakeContent : IContentService
    {
        public ConcurrentDictionary<string, string> Texts { get; } = new();
        public ConcurrentQueue<string> Reads { get; } = new();

        public Task<(string Value, bool Success)> GetContentAsync(string key, string defaultValue, Guid languageKey, ContentFormat? contentType, string application = null, IReadOnlyDictionary<string, string> translations = null)
        {
            if (key != null) Reads.Enqueue(key);
            return Task.FromResult((key != null && Texts.TryGetValue(key, out var text) ? text : defaultValue, true));
        }

        public Task SetContentAsync(string key, string value, Guid languageKey, ContentFormat contentType, string application = null) => Task.CompletedTask;
        public Task ClearCacheAsync() => Task.CompletedTask;
    }

    private sealed class FakeDelivery : IContentDeliveryService
    {
        public ContentDeliveryStatus Status => new() { Delivery = ContentDelivery.Live, SinceUtc = DateTime.UtcNow };
        public event EventHandler StatusChanged { add { } remove { } }
        public event EventHandler<ContentChangedEventArgs> ContentChanged;
        public int Listeners => ContentChanged?.GetInvocationList().Length ?? 0;
        public void Change(Guid languageKey, params string[] keys) => ContentChanged?.Invoke(this, new ContentChangedEventArgs("App", languageKey, keys.ToHashSet()));
    }

    private sealed class FakeLanguages : ILanguageStateService
    {
        public event EventHandler<LanguageLoadedEventArgs> LanguageLoadedEvent { add { } remove { } }
        public event EventHandler<LanguageChangedEventArgs> LanguageChangedEvent;
        public event EventHandler<DeveloperModeEventArgs> DeveloperModeEvent { add { } remove { } }
        public Language Selected { get; set; }
        public Language[] Languages { get; set; } = [];
        public bool DeveloperMode { get; set; }
        public int Listeners => LanguageChangedEvent?.GetInvocationList().Length ?? 0;
        public Task<Language[]> ReloadAsync() => Task.FromResult(Languages);
        public void RaiseLanguageChanged() => LanguageChangedEvent?.Invoke(this, new LanguageChangedEventArgs());
    }
}
