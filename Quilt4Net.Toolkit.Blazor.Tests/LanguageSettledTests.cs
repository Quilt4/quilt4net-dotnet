using AwesomeAssertions;
using Blazored.LocalStorage;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quilt4Net.Toolkit.Features.Content;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>When the selected language is final, and which events say so.</summary>
public class LanguageSettledTests
{
    private static readonly Language English = new() { Key = Guid.Empty, Name = "English" };
    private static readonly Language Swedish = new() { Key = Guid.NewGuid(), Name = "Svenska" };
    private static readonly Language German = new() { Key = Guid.NewGuid(), Name = "Deutsch" };

    private readonly TaskCompletionSource<Language[]> _list = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Mock<ILocalStorageService> _storage = new();
    private readonly List<string> _events = [];

    [Fact]
    public async Task It_is_settled_when_the_stored_language_is_selected()
    {
        var sut = Create(stored: Swedish.Key);
        var before = sut.WhenSettledAsync().IsCompleted;

        _list.SetResult([English, Swedish]);
        await SettledAsync(sut);

        before.Should().BeFalse();
        sut.Selected.Should().BeSameAs(Swedish);
    }

    [Fact]
    public async Task The_stored_language_is_selected_in_one_step()
    {
        var sut = Create(stored: Swedish.Key);

        _list.SetResult([German, Swedish]);
        await SettledAsync(sut);

        _events.Should().Equal(["changed:Svenska", "loaded:Svenska"], "an event on a language that is then replaced makes a subscriber read the wrong text");
        _storage.Verify(x => x.SetItemAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "nothing was chosen, so the stored choice is not written over");
    }

    [Fact]
    public async Task Without_a_stored_language_the_first_one_is_selected()
    {
        var sut = Create(stored: null);

        _list.SetResult([German, Swedish]);
        await SettledAsync(sut);

        sut.Selected.Should().BeSameAs(German);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_language_the_host_selects_while_loading_wins_over_the_stored_one(bool theDefaultLanguage)
    {
        var chosen = theDefaultLanguage ? English : German;
        var sut = Create(stored: Swedish.Key);

        sut.Selected = chosen;
        _list.SetResult([English, Swedish, German]);
        await SettledAsync(sut);

        sut.Selected.Should().BeSameAs(chosen);
    }

    [Fact]
    public async Task It_settles_when_the_browser_storage_cannot_be_read()
    {
        var sut = Create(stored: null, failure: new InvalidOperationException("JavaScript interop calls cannot be issued at this time."));

        _list.SetResult([English, Swedish]);
        await SettledAsync(sut);

        sut.Selected.Should().BeSameAs(English);
    }

    [Fact]
    public async Task It_settles_when_the_languages_cannot_be_loaded()
    {
        var sut = Create(stored: Swedish.Key);

        _list.SetException(new HttpRequestException("unreachable"));
        await SettledAsync(sut);

        sut.Selected.Should().NotBeNull();
    }

    [Fact]
    public async Task A_reload_during_start_does_not_lose_the_stored_language()
    {
        var sut = Create(stored: Swedish.Key);

        var reload = sut.ReloadAsync();
        _list.SetResult([German, Swedish]);
        await reload.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        sut.Selected.Should().BeSameAs(Swedish);
    }

    [Fact]
    public async Task A_string_read_during_start_is_in_the_stored_language()
    {
        var sut = Create(stored: Swedish.Key);
        var content = new Mock<IContentService>();
        content.Setup(x => x.GetContentAsync("k", "Hello", Swedish.Key, ContentFormat.String, null, null)).ReturnsAsync(("Hej", true));

        var read = new Quilt4ContentService(content.Object, sut).GetAsync("k", "Hello");
        _list.SetResult([English, Swedish]);

        (await read.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Should().Be("Hej");
    }

    [Fact]
    public async Task A_slow_language_list_holds_the_text_back_for_a_limited_time_only()
    {
        var sut = Create(stored: Swedish.Key);

        var first = sut.WaitUntilSettledAsync();
        var early = first.IsCompleted;
        await first.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        early.Should().BeFalse();
        sut.WhenSettledAsync().IsCompleted.Should().BeFalse();
        sut.WaitUntilSettledAsync().IsCompleted.Should().BeTrue("a later page must not wait the same time again");
    }

    private LanguageStateService Create(Guid? stored, Exception failure = null)
    {
        var languages = new Mock<ILanguageService>();
        languages.Setup(x => x.GetLanguagesAsync(It.IsAny<bool>())).Returns(_list.Task);
        var read = _storage.Setup(x => x.GetItemAsync<Guid?>("Language.Selected", It.IsAny<CancellationToken>()));
        if (failure == null) read.ReturnsAsync(stored);
        else read.Throws(failure);

        var sut = new LanguageStateService(languages.Object, _storage.Object, Mock.Of<IRemoteContentCallService>(), NullLogger<LanguageStateService>.Instance);
        sut.LanguageChangedEvent += (_, _) => _events.Add($"changed:{sut.Selected.Name}");
        sut.LanguageLoadedEvent += (_, _) => _events.Add($"loaded:{sut.Selected.Name}");
        return sut;
    }

    private static Task SettledAsync(LanguageStateService sut) => sut.WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
}
