using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quilt4Net.Toolkit.Blazor.Features.Content;
using Quilt4Net.Toolkit.Blazor.Features.Panel;
using Quilt4Net.Toolkit.Features.Content;
using Radzen;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>The Connection tab says how a content change reaches the application, and why when it is not live.</summary>
public class ContentDeliveryViewTests : BunitContext
{
    private readonly FakeDelivery _delivery = new();

    public ContentDeliveryViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddRadzenComponents();
    }

    [Theory]
    [InlineData(ContentDelivery.Live, null, "Live (SignalR)", "within seconds")]
    [InlineData(ContentDelivery.Connecting, null, "Connecting", "Opening")]
    [InlineData(ContentDelivery.Periodic, null, "Periodic", "not set up")]
    [InlineData(ContentDelivery.Periodic, "There is no SignalR connection.", "Periodic", "There is no SignalR connection.")]
    [InlineData(ContentDelivery.NoApiKey, null, "No API key", "its own default")]
    public void The_way_in_use_is_named_and_explained(ContentDelivery delivery, string problem, string label, string explanation)
    {
        Services.AddSingleton<IContentDeliveryService>(_delivery);
        _delivery.Status = Status(delivery, problem);

        var cut = Render<ContentDeliveryView>();

        cut.Find(".rz-badge").TextContent.Trim().Should().Be(label);
        cut.Markup.Should().Contain(explanation);
        if (problem != null) cut.Markup.Should().NotContain("not set up");
    }

    [Fact]
    public void A_lost_connection_shows_without_a_reload()
    {
        Services.AddSingleton<IContentDeliveryService>(_delivery);
        var cut = Render<ContentDeliveryView>();
        cut.Markup.Should().Contain("Live (SignalR)");

        _delivery.Change(Status(ContentDelivery.Periodic, "There is no SignalR connection."));

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Periodic").And.Contain("There is no SignalR connection."));
    }

    [Fact]
    public void Nothing_is_shown_without_content()
    {
        Render<ContentDeliveryView>().Markup.Trim().Should().BeEmpty();
    }

    [Fact]
    public void The_connection_tab_shows_it_with_the_loaded_languages()
    {
        var content = new Mock<IRemoteContentCallService>();
        content.Setup(x => x.GetCacheStatus()).Returns([]);
        Services.AddSingleton(content.Object);
        Services.AddSingleton<IContentDeliveryService>(_delivery);

        var cut = Render<Quilt4NetConnectionView>(x => x.Add(p => p.Checks, []));

        cut.Find("strong").TextContent.Should().Be("Content");
        cut.FindAll(".rz-badge").Select(x => x.TextContent.Trim()).Should().Equal(["Live (SignalR)", "Not loaded"], "how a change arrives comes before what is loaded");
        cut.Markup.Should().Contain("Nothing is loaded in bulk yet.");
    }

    private static ContentDeliveryStatus Status(ContentDelivery delivery, string problem = null) => new() { Delivery = delivery, SinceUtc = DateTime.UtcNow, Problem = problem };

    private sealed class FakeDelivery : IContentDeliveryService
    {
        public ContentDeliveryStatus Status { get; set; } = ContentDeliveryViewTests.Status(ContentDelivery.Live);
        public event EventHandler StatusChanged;
        public event EventHandler<ContentChangedEventArgs> ContentChanged { add { } remove { } }

        public void Change(ContentDeliveryStatus status)
        {
            Status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
