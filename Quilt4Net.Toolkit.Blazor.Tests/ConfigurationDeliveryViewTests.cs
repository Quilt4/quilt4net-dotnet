using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Quilt4Net.Toolkit.Blazor.Features.Configuration;
using Quilt4Net.Toolkit.Blazor.Framework;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Radzen;
using Xunit;

namespace Quilt4Net.Toolkit.Blazor.Tests;

/// <summary>
/// The configuration list says how a change reaches the application, also when Quilt4Net is not reached,
/// and follows values that arrive while it is open.
/// </summary>
public class ConfigurationDeliveryViewTests : BunitContext
{
    private readonly FakeDelivery _delivery = new();
    private readonly FakeConfiguration _configuration = new();
    private readonly FakeConnection _connection = new();

    public ConfigurationDeliveryViewTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IConfigurationDeliveryService>(_delivery);
        Services.AddSingleton<IRemoteConfigurationService>(_configuration);
        Services.AddSingleton<IConnectionService>(_connection);
        Services.AddRadzenComponents();
    }

    [Theory]
    [InlineData(ConfigurationDelivery.Live, "Live (SignalR)", "at once")]
    [InlineData(ConfigurationDelivery.Polling, "Polling", "every minute")]
    [InlineData(ConfigurationDelivery.Connecting, "Connecting", "Opening")]
    [InlineData(ConfigurationDelivery.OnRead, "On read", "not set up")]
    [InlineData(ConfigurationDelivery.NoApiKey, "No API key", "its own default")]
    public void The_way_in_use_is_named_and_explained(ConfigurationDelivery delivery, string label, string explanation)
    {
        _delivery.Status = Status(delivery);

        var cut = Render<RemoteConfigurationAdmin>();

        var view = cut.Find(".quilt4net-delivery");
        view.QuerySelector(".rz-badge")!.TextContent.Trim().Should().Be(label);
        view.TextContent.Should().Contain(explanation);
    }

    [Fact]
    public void A_lost_connection_shows_without_a_reload_and_says_why()
    {
        _delivery.Status = Status(ConfigurationDelivery.Live);
        var cut = Render<RemoteConfigurationAdmin>();

        _delivery.Change(Status(ConfigurationDelivery.Polling) with { Problem = "There is no SignalR connection." });

        cut.WaitForAssertion(() => cut.Find(".quilt4net-delivery").TextContent.Should().Contain("Polling").And.Contain("There is no SignalR connection."));
    }

    [Fact]
    public void The_time_since_the_last_values_goes_on_while_nothing_changes()
    {
        var interval = DeliveryView.ClockInterval;
        DeliveryView.ClockInterval = TimeSpan.FromMilliseconds(50);
        try
        {
            _delivery.Status = Status(ConfigurationDelivery.Live) with { LastReceivedUtc = DateTime.UtcNow };
            var cut = Render<ConfigurationDeliveryView>();

            cut.WaitForAssertion(() => cut.Markup.Should().Contain("received 2 s ago"), TimeSpan.FromSeconds(10));
        }
        finally
        {
            DeliveryView.ClockInterval = interval;
        }
    }

    [Fact]
    public void The_status_shows_also_when_quilt4net_is_not_reached()
    {
        _delivery.Status = Status(ConfigurationDelivery.NoApiKey);
        _connection.Result = new ConnectionResult { Success = false, Message = "No API key." };

        var cut = Render<RemoteConfigurationAdmin>();

        cut.Markup.Should().Contain("Not connected to Quilt4Net");
        cut.Find(".quilt4net-delivery").TextContent.Should().Contain("No API key");
    }

    [Fact]
    public void Values_that_arrive_while_the_list_is_open_are_shown()
    {
        _configuration.Entries = [Entry("Feature.Old")];
        var cut = Render<RemoteConfigurationAdmin>();
        cut.Markup.Should().Contain("Feature.Old");

        _configuration.Entries = [Entry("Feature.New")];
        _delivery.RaiseValuesChanged();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Feature.New"));
    }

    [Theory]
    [InlineData("config:read", false)]
    [InlineData("config:write", true)]
    public void A_key_that_may_only_read_is_offered_no_changes(string scope, bool mayChange)
    {
        _connection.Result = new ConnectionResult { Success = true, Capabilities = new WhoAmIResponse { Scopes = [scope] } };
        _configuration.Entries = [Entry("Feature.A")];

        var cut = Render<RemoteConfigurationAdmin>();

        cut.Markup.Should().Contain("Feature.A");
        cut.Markup.Contains("delete", StringComparison.Ordinal).Should().Be(mayChange);
    }

    private static ConfigurationDeliveryStatus Status(ConfigurationDelivery delivery) => new()
    {
        Delivery = delivery,
        SinceUtc = DateTime.UtcNow,
        PollInterval = delivery == ConfigurationDelivery.Polling ? TimeSpan.FromMinutes(1) : null
    };

    private static ConfigurationResponse Entry(string key) => new()
    {
        Key = key,
        Application = null,
        Environment = null,
        Instance = null,
        Value = "true",
        DefaultValue = "true",
        ValueType = "Boolean",
        LastUsed = null,
        Ttl = null
    };

    private sealed class FakeDelivery : IConfigurationDeliveryService
    {
        public ConfigurationDeliveryStatus Status { get; set; } = ConfigurationDeliveryViewTests.Status(ConfigurationDelivery.Live);
        public event EventHandler StatusChanged;
        public event EventHandler ValuesChanged;

        public void Change(ConfigurationDeliveryStatus status)
        {
            Status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RaiseValuesChanged() => ValuesChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeConfiguration : IRemoteConfigurationService
    {
        public ConfigurationResponse[] Entries { get; set; } = [];
        public Task<ConfigurationResponse[]> GetAsync() => Task.FromResult(Entries);
        public ValueTask<T> GetAsync<T>(string key, T fallback = default, TimeSpan? ttl = null, string application = "") => new(fallback);
        public ValueTask<bool> GetToggleAsync(string key, bool fallback = default, TimeSpan? ttl = null, string application = "") => new(fallback);
        public Task DeleteAsync(string key, string application, string environment, string instance) => Task.CompletedTask;
        public Task SetAsync(string key, string application, string environment, string instance, string value) => Task.CompletedTask;
    }

    private sealed class FakeConnection : IConnectionService
    {
        public ConnectionResult Result { get; set; } = new() { Success = true, Capabilities = new WhoAmIResponse { Scopes = ["config:write"] } };
        public Task<ConnectionResult> CanConnectAsync(Service service) => Task.FromResult(Result);
    }
}
