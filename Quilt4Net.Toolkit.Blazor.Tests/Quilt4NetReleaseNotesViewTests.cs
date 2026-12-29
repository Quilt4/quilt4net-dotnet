using AngleSharp.Dom;
using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quilt4Net.Toolkit.Blazor.Features.Panel;
using Quilt4Net.Toolkit.Blazor.Framework;
using Quilt4Net.Toolkit.Features.ReleaseNotes;
using Quilt4Net.Toolkit.Framework;
using Radzen.Blazor;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>The versions a user of the application can be told about, with where each was released.</summary>
public class Quilt4NetReleaseNotesViewTests : BunitContext
{
    private readonly Mock<IReleaseNoteService> _service = new();

    public Quilt4NetReleaseNotesViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_service.Object);
    }

    [Fact]
    public void Each_version_shows_its_changes_and_where_it_was_released()
    {
        Answers(null, Delta(false,
            new ReleaseNoteDto
            {
                Version = "1.2.0", Markdown = "**Faster** pages",
                Changes = [new ReleaseNoteChangeDto { Label = "Feature", Text = "Search by date" }, new ReleaseNoteChangeDto { Text = "Faster start" }],
                Releases = [Released("Production", 20), Released("Test", 18)]
            },
            Note("1.1.0")));

        var cut = Render<Quilt4NetReleaseNotesView>();

        Versions(cut).Should().Equal("1.2.0", "1.1.0");
        var newest = cut.FindAll("[data-version]")[0];
        newest.TextContent.Should().Contain("Feature").And.Contain("Search by date").And.Contain("Faster start")
            .And.Contain("Production 2026-12-20").And.Contain("Test 2026-12-18");
        newest.QuerySelector("strong").TextContent.Should().Be("Faster");
        cut.FindAll("[data-version]")[1].TextContent.Should().Contain("No release recorded");
    }

    [Fact]
    public void The_whole_history_is_asked_for_without_pre_releases()
    {
        Answers(null, Delta(false, Note("1.1.0")));

        Render<Quilt4NetReleaseNotesView>();

        _service.Verify(x => x.GetRangeAsync("0.0.0-0", null, It.Is<ReleaseNoteQuery>(q => q.Environment == null && !q.IncludePreRelease), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void Html_in_a_summary_is_shown_as_text()
    {
        Answers(null, Delta(false, new ReleaseNoteDto { Version = "1.0.0", Markdown = "Hi <b class=\"injected\">there</b>" }));

        var cut = Render<Quilt4NetReleaseNotesView>();

        cut.FindAll("b.injected").Should().BeEmpty();
        cut.Markup.Should().Contain("&lt;b");
    }

    [Fact]
    public async Task Pre_releases_are_marked_and_shown_when_asked_for()
    {
        Answers(null, Delta(false, Note("1.0.0")));
        _service.Setup(x => x.GetRangeAsync(It.IsAny<string>(), null, It.Is<ReleaseNoteQuery>(q => q.IncludePreRelease), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Delta(false, Note("1.1.0-beta.1") with { IsPreRelease = true }, Note("1.0.0")));
        var cut = Render<Quilt4NetReleaseNotesView>();

        await cut.InvokeAsync(() => cut.FindComponent<RadzenCheckBox<bool>>().Instance.ValueChanged.InvokeAsync(true));

        Versions(cut).Should().Equal("1.1.0-beta.1", "1.0.0");
        cut.FindAll("[data-version]")[0].TextContent.Should().Contain("Pre-release");
        cut.FindAll("[data-version]")[1].TextContent.Should().NotContain("Pre-release");
    }

    [Fact]
    public async Task Choosing_an_environment_asks_for_it_and_keeps_the_other_choices()
    {
        Answers(null, Delta(false, Note("1.1.0") with { Releases = [Released("Test", 2)] }, Note("1.0.0") with { Releases = [Released("Production", 1)] }));
        _service.Setup(x => x.GetRangeAsync(It.IsAny<string>(), null, It.Is<ReleaseNoteQuery>(q => q.Environment == "Production"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Delta(false, Note("1.0.0") with { Releases = [Released("Production", 1)] }));
        var cut = Render<Quilt4NetReleaseNotesView>();

        await ChooseEnvironment(cut, "Production");

        Versions(cut).Should().Equal("1.0.0");
        cut.FindComponent<RadzenDropDown<string>>().Instance.Data.Cast<string>().Should().Equal("Production", "Test");
    }

    [Fact]
    public async Task An_answer_to_an_earlier_choice_does_not_replace_the_latest()
    {
        var slow = new TaskCompletionSource<ReleaseNoteDeltaDto>();
        Answers(null, Delta(false, Note("1.0.0") with { Releases = [Released("Production", 1), Released("Test", 1)] }));
        _service.Setup(x => x.GetRangeAsync(It.IsAny<string>(), null, It.Is<ReleaseNoteQuery>(q => q.Environment == "Test"), It.IsAny<CancellationToken>())).Returns(slow.Task);
        _service.Setup(x => x.GetRangeAsync(It.IsAny<string>(), null, It.Is<ReleaseNoteQuery>(q => q.Environment == "Production"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Delta(false, Note("2.0.0")));
        var cut = Render<Quilt4NetReleaseNotesView>();

        var first = ChooseEnvironment(cut, "Test");
        await ChooseEnvironment(cut, "Production");
        slow.SetResult(Delta(false, Note("3.0.0")));
        await first;

        Versions(cut).Should().Equal("2.0.0");
    }

    [Fact]
    public void Older_versions_are_added_below_without_repeating_the_one_they_start_from()
    {
        Answers(null, Delta(true, Note("1.3.0"), Note("1.2.0")));
        Answers("1.2.0", Delta(false, Note("1.2.0"), Note("1.1.0")));
        var cut = Render<Quilt4NetReleaseNotesView>();

        ShowOlder(cut).Click();

        Versions(cut).Should().Equal("1.3.0", "1.2.0", "1.1.0");
        ShowOlder(cut).Should().BeNull("there is nothing older");
    }

    [Fact]
    public void Older_versions_that_could_not_be_read_can_be_asked_for_again()
    {
        Answers(null, Delta(true, Note("1.3.0"), Note("1.2.0")));
        Answers("1.2.0", ReleaseNoteDeltaDto.Empty);
        var cut = Render<Quilt4NetReleaseNotesView>();

        ShowOlder(cut).Click();

        Versions(cut).Should().Equal("1.3.0", "1.2.0");
        cut.Markup.Should().Contain("could not be read");

        Answers("1.2.0", Delta(false, Note("1.2.0"), Note("1.1.0")));
        ShowOlder(cut).Click();

        Versions(cut).Should().Equal("1.3.0", "1.2.0", "1.1.0");
        cut.Markup.Should().NotContain("could not be read");
    }

    [Fact]
    public void An_empty_list_says_that_the_reading_may_have_failed()
    {
        Answers(null, ReleaseNoteDeltaDto.Empty);

        var cut = Render<Quilt4NetReleaseNotesView>();

        cut.Markup.Should().Contain("No release notes").And.Contain("log");
        ShowOlder(cut).Should().BeNull();
    }

    [Fact]
    public void It_says_how_to_set_it_up_when_the_host_has_not()
    {
        Services.AddSingleton<IReleaseNoteService>(_ => null);

        Render<Quilt4NetReleaseNotesView>().Markup.Should().Contain("not set up").And.Contain("release:read");
    }

    [Fact]
    public void The_tab_needs_the_service_the_area_and_the_scope()
    {
        Visible().Should().HaveFlag(Quilt4NetPanelTabs.ReleaseNotes, "the server does not say otherwise");
        Visible(new WhoAmIResponse { Areas = ["Documentation"], Scopes = ["release:read"] }).Should().HaveFlag(Quilt4NetPanelTabs.ReleaseNotes);
        Visible(new WhoAmIResponse { Areas = ["Content"], Scopes = ["release:read"] }).Should().NotHaveFlag(Quilt4NetPanelTabs.ReleaseNotes);
        Visible(new WhoAmIResponse { Areas = ["Documentation"], Scopes = ["content:read"] }).Should().NotHaveFlag(Quilt4NetPanelTabs.ReleaseNotes);
    }

    [Fact]
    public void The_panel_opens_on_the_tab()
    {
        Answers(null, Delta(false, Note("1.4.0")));

        var cut = Render<Quilt4NetPanel>(p => p.Add(x => x.SelectedTab, Quilt4NetPanelTabs.ReleaseNotes));

        cut.WaitForElement("[role=tab][aria-selected=true] .rz-tabview-title").TextContent.Trim().Should().Be("Release notes");
        cut.WaitForElement("[data-version='1.4.0']");
    }

    private Quilt4NetPanelTabs Visible(WhoAmIResponse whoAmI = null)
        => Quilt4NetPanelVisibility.Visible(Services,
            whoAmI == null ? [] : [new Quilt4NetEndpointCheck(new Quilt4NetEndpoint("Content", "https://quilt4net.com/", "key"), true, 200, 12, whoAmI, "4.3.66", null)],
            Quilt4NetPanelTabs.All, inBrowser: false);

    private void Answers(string toVersion, ReleaseNoteDeltaDto delta)
        => _service.Setup(x => x.GetRangeAsync("0.0.0-0", toVersion, It.Is<ReleaseNoteQuery>(q => q.Environment == null && !q.IncludePreRelease), It.IsAny<CancellationToken>())).ReturnsAsync(delta);

    private static Task ChooseEnvironment(IRenderedComponent<Quilt4NetReleaseNotesView> cut, string environment)
        => cut.InvokeAsync(() => cut.FindComponent<RadzenDropDown<string>>().Instance.ValueChanged.InvokeAsync(environment));

    private static IElement ShowOlder(IRenderedComponent<Quilt4NetReleaseNotesView> cut)
        => cut.FindAll("button").SingleOrDefault(x => x.TextContent.Contains("Show older"));

    private static IEnumerable<string> Versions(IRenderedComponent<Quilt4NetReleaseNotesView> cut)
        => cut.FindAll("[data-version]").Select(x => x.GetAttribute("data-version"));

    private static ReleaseNoteDeltaDto Delta(bool truncated, params ReleaseNoteDto[] notes) => new() { Notes = notes, Truncated = truncated };

    private static ReleaseNoteDto Note(string version) => new() { Version = version, Changes = [new ReleaseNoteChangeDto { Text = $"Change in {version}" }] };

    private static ReleaseNoteReleaseDto Released(string environment, int day)
        => new() { Environment = environment, ReleasedUtc = new DateTime(2026, 12, day, 9, 0, 0, DateTimeKind.Utc) };
}
