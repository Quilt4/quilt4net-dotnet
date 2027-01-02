using System.Collections.Concurrent;
using AwesomeAssertions;
using Blazored.LocalStorage;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quilt4Net.Toolkit.Blazor.Features.Content.Pages;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.Content.Pages;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Radzen;
using Radzen.Blazor;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>
/// What a component shows and asks for while the user's stored language is still being restored.
/// </summary>
/// <remarks>
/// The components read their text at once, in the default language, and then again when the stored language
/// was in place, so the page showed one language and then the other.
/// </remarks>
public class FirstRenderLanguageTests : BunitContext
{
    private static readonly Language English = new() { Key = Guid.Empty, Name = "English" };
    private static readonly Language Swedish = new() { Key = Guid.NewGuid(), Name = "Svenska" };

    private readonly TaskCompletionSource<Language[]> _list = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<Guid> _asked = new();

    public FirstRenderLanguageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule(_ => true).Setup<string>("getInnerHtml", _ => true).SetResult("<b>Built in</b>");

        var languages = new Mock<ILanguageService>();
        languages.Setup(x => x.GetLanguagesAsync(It.IsAny<bool>())).Returns(_list.Task);
        var storage = new Mock<ILocalStorageService>();
        storage.Setup(x => x.GetItemAsync<Guid?>("Language.Selected", It.IsAny<CancellationToken>())).ReturnsAsync(Swedish.Key);
        Services.AddSingleton<ILanguageStateService>(new LanguageStateService(languages.Object, storage.Object, Mock.Of<IRemoteContentCallService>(), NullLogger<LanguageStateService>.Instance));

        var content = new Mock<IContentService>();
        content.Setup(x => x.GetContentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ContentFormat?>(), It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
            .ReturnsAsync((string _, string _, Guid language, ContentFormat? _, string _, IReadOnlyDictionary<string, string> _) => (Text(language), true));
        content.Setup(x => x.GetContentResultAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ContentFormat?>(), It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
            .ReturnsAsync((string _, string _, Guid language, ContentFormat? _, string _, IReadOnlyDictionary<string, string> _) =>
                new ContentResult { Value = Text(language), Success = true, Source = ContentSource.Server, Stale = false });
        Services.AddSingleton(content.Object);

        var pages = new Mock<IContentPageReader> { CallBase = true };
        pages.Setup(x => x.GetTreeAsync(It.IsAny<Guid>(), It.IsAny<string>()))
            .ReturnsAsync((Guid language, string _) => [new ContentMenuItemDto { Id = "1", Slug = "p", Title = Text(language), ShowInMenu = true }]);
        pages.Setup(x => x.GetBySlugAsync("p", It.IsAny<Guid>(), It.IsAny<string>()))
            .ReturnsAsync((string _, Guid language, string _) => new ContentPageDto { Slug = "p", Title = Text(language), Sections = [], Ancestors = [] });
        Services.AddSingleton(pages.Object);

        Services.AddSingleton(Mock.Of<IPageBreadcrumbAdapter>());
        Services.AddSingleton(Mock.Of<IHostEnvironment>());
        Services.AddSingleton(Mock.Of<IEditContentService>());
        Services.AddSingleton<IContentSourceService>(new ContentSourceService());
        Services.AddLogging();
        Services.AddRadzenComponents();
    }

    public static TheoryData<string> Components => ["label", "text", "button", "content", "menu", "page", "column"];

    [Theory]
    [MemberData(nameof(Components))]
    public void The_first_text_is_in_the_stored_language(string component)
    {
        var cut = Render(Fragment(component));
        cut.Markup.Should().NotContain("Hello").And.NotContain("Built in").And.NotContain("No content");
        _asked.Should().BeEmpty("the language to ask for is not known yet");

        _list.SetResult([English, Swedish]);

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Hej"), TimeSpan.FromSeconds(5));
        _asked.Should().Equal([Swedish.Key], "one read, in the right language");
    }

    [Theory]
    [MemberData(nameof(Components))]
    public void A_later_change_of_language_is_followed(string component)
    {
        _list.SetResult([English, Swedish]);
        var cut = Render(Fragment(component));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Hej"), TimeSpan.FromSeconds(5));

        Services.GetRequiredService<ILanguageStateService>().Selected = English;

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Hello"), TimeSpan.FromSeconds(5));
    }

    private string Text(Guid language)
    {
        _asked.Enqueue(language);
        return language == Swedish.Key ? "Hej" : "Hello";
    }

    private static RenderFragment Fragment(string component) => component switch
    {
        "label" => Of<Quilt4RadzenLabel>(("TextKey", "k"), ("DefaultText", "Hello")),
        "text" => Of<Quilt4Text>(("Key", "k"), ("Default", "Hello")),
        "button" => Of<Quilt4Button>(("TextKey", "k"), ("DefaultText", "Hello")),
        "content" => Of<Quilt4Content>(("Key", "k"), ("ChildContent", (RenderFragment)(b => b.AddMarkupContent(0, "Default")))),
        "menu" => Of<ContentMenu>(),
        "page" => Of<ContentPageView>(("Slug", "p")),
        "column" => Of<RadzenDataGrid<string>>(("Data", new[] { "a" }), ("Columns", Of<Quilt4RadzenDataGridColumn<string>>(("TitleKey", "k"), ("DefaultTitle", "Hello")))),
        _ => throw new ArgumentOutOfRangeException(nameof(component)),
    };

    private static RenderFragment Of<T>(params (string Name, object Value)[] parameters) where T : IComponent => builder =>
    {
        builder.OpenComponent<T>(0);
        foreach (var (name, value) in parameters) builder.AddComponentParameter(1, name, value);
        builder.CloseComponent();
    };
}
