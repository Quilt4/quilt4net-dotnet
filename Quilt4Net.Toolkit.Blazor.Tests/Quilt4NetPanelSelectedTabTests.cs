using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quilt4Net.Toolkit.Blazor.Features.Panel;
using Quilt4Net.Toolkit.Features.Health;
using Quilt4Net.Toolkit.Features.HeartbeatReporting;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>
/// The panel tells the page which tab the user chose and follows the page's own choice, so the page can
/// keep the open tab in its address.
/// </summary>
public class Quilt4NetPanelSelectedTabTests : BunitContext
{
    private readonly List<Quilt4NetPanelTabs> _reported = [];

    public Quilt4NetPanelSelectedTabTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var heartbeat = new Mock<IHeartbeatStatus>();
        heartbeat.Setup(x => x.Current).Returns(new HeartbeatState());
        Services.AddSingleton(heartbeat.Object);
        Services.AddSingleton(Mock.Of<IHealthService>());
    }

    [Fact]
    public void Choosing_a_tab_tells_the_page_which_one()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Connection);

        Choose(cut, "Health");

        _reported.Should().Equal(Quilt4NetPanelTabs.Health);
        OpenTab(cut).Should().Be("Health");
    }

    [Fact]
    public void Choosing_the_open_tab_tells_nothing()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Health);

        Choose(cut, "Health");

        _reported.Should().BeEmpty();
        OpenTab(cut).Should().Be("Health");
    }

    [Fact]
    public void Opening_on_a_tab_tells_nothing()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Heartbeat);

        OpenTab(cut).Should().Be("Heartbeat");
        _reported.Should().BeEmpty();
    }

    [Fact]
    public void The_panel_follows_the_page_to_another_tab()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Connection);

        cut.Render(p => p.Add(x => x.SelectedTab, Quilt4NetPanelTabs.Health));

        OpenTab(cut).Should().Be("Health");
        _reported.Should().BeEmpty("the page already knows");
    }

    [Fact]
    public void The_panel_follows_the_page_back_after_the_user_chose_a_tab()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Connection);
        Choose(cut, "Health");
        cut.Render(p => p.Add(x => x.SelectedTab, Quilt4NetPanelTabs.Health));

        cut.Render(p => p.Add(x => x.SelectedTab, Quilt4NetPanelTabs.Connection));

        OpenTab(cut).Should().Be("Connection");
        _reported.Should().Equal(Quilt4NetPanelTabs.Health);
    }

    [Fact]
    public void A_page_that_draws_again_with_the_same_tab_leaves_the_user_where_they_are()
    {
        var cut = RenderPanel(Quilt4NetPanelTabs.Heartbeat);
        Choose(cut, "Health");

        cut.Render(p => p.Add(x => x.SelectedTab, Quilt4NetPanelTabs.Heartbeat));

        OpenTab(cut).Should().Be("Health");
    }

    [Theory]
    [InlineData(Quilt4NetPanelTabs.Content)]
    [InlineData(Quilt4NetPanelTabs.None)]
    [InlineData(Quilt4NetPanelTabs.All)]
    [InlineData((Quilt4NetPanelTabs)4096)]
    public void A_tab_that_does_not_show_opens_the_first_one_without_telling_the_page(Quilt4NetPanelTabs tab)
    {
        var opened = RenderPanel(tab);
        OpenTab(opened).Should().Be("Connection");

        var moved = RenderPanel(Quilt4NetPanelTabs.Health);
        moved.Render(p => p.Add(x => x.SelectedTab, tab));
        OpenTab(moved).Should().Be("Connection");

        _reported.Should().BeEmpty("the address must not change before the user has done anything");
    }

    [Fact]
    public void The_tab_told_is_the_one_chosen_when_the_page_leaves_some_out()
    {
        var cut = Render<Quilt4NetPanel>(p => p
            .Add(x => x.Tabs, Quilt4NetPanelTabs.Heartbeat | Quilt4NetPanelTabs.Health)
            .Add(x => x.SelectedTabChanged, _reported.Add));

        Choose(cut, "Health");

        _reported.Should().Equal(Quilt4NetPanelTabs.Health);
    }

    [Fact]
    public void A_page_that_does_not_listen_works_as_before()
    {
        var cut = Render<Quilt4NetPanel>();

        Choose(cut, "Health");

        OpenTab(cut).Should().Be("Health");
    }

    private IRenderedComponent<Quilt4NetPanel> RenderPanel(Quilt4NetPanelTabs selected)
        => Render<Quilt4NetPanel>(p => p
            .Add(x => x.SelectedTab, selected)
            .Add(x => x.SelectedTabChanged, _reported.Add));

    private static void Choose(IRenderedComponent<Quilt4NetPanel> cut, string text)
    {
        cut.WaitForElement("[role=tab]");
        cut.FindAll("[role=tab]").Single(x => x.TextContent.Contains(text)).Click();
    }

    private static string OpenTab(IRenderedComponent<Quilt4NetPanel> cut)
    {
        cut.WaitForElement("[role=tab]");
        return cut.Find("[role=tab][aria-selected=true] .rz-tabview-title").TextContent.Trim();
    }
}
