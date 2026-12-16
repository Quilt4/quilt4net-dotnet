using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quilt4Net.Toolkit.Features.FeatureToggle;
using Quilt4Net.Toolkit.Framework;
using Xunit;

namespace Quilt4Net.Toolkit.Live.Tests;

/// <summary>
/// The live connection against a real SignalR server in the process: a change takes effect without a
/// call, and the host polls for as long as nothing is pushed.
/// </summary>
public class LiveConfigurationTests
{
    private const string Toggle = "New.Accounts";

    [Fact]
    public async Task A_change_on_the_server_takes_effect_without_the_host_asking()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Values[("", Toggle)] = "False";
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);
        (await host.Toggles.GetToggleAsync(Toggle, fallback: true)).Should().BeFalse();

        server.Values[("", Toggle)] = "True";
        await server.PushAsync();

        await EventuallyAsync(() => host.Toggles.GetToggleAsync(Toggle, fallback: false));
        server.HttpCalls.Should().BeEmpty("the values came over the connection, the first ones included");
    }

    [Fact]
    public async Task An_application_read_later_is_pushed_too()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Values[("Shop", Toggle)] = "False";
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);
        (await host.Toggles.GetToggleAsync(Toggle, fallback: true, application: "Shop")).Should().BeFalse();
        await Eventually(() => server.Subscriptions.Single().Applications.Contains("Shop"));

        server.Values[("Shop", Toggle)] = "True";
        await server.PushAsync();

        await EventuallyAsync(() => host.Toggles.GetToggleAsync(Toggle, fallback: false, application: "Shop"));
    }

    [Fact]
    public async Task A_lost_connection_turns_to_polling_and_back_to_live_with_what_changed_meanwhile()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.Values[("", Toggle)] = "False";
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);

        await server.StopAsync();
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Polling);
        host.Status.Problem.Should().NotBeNullOrEmpty();
        (await host.Toggles.GetToggleAsync(Toggle, fallback: true)).Should().BeFalse("the last value is kept while the server is away");

        server.Values[("", Toggle)] = "True";
        await server.StartAgainAsync();

        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);
        host.Status.Problem.Should().BeNull();
        (await host.Toggles.GetToggleAsync(Toggle, fallback: false)).Should().BeTrue();
    }

    [Fact]
    public async Task A_server_without_the_hub_is_polled()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync(withHub: false);
        server.Values[("", Toggle)] = "False";
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Polling);
        (await host.Toggles.GetToggleAsync(Toggle, fallback: true)).Should().BeFalse();

        server.Values[("", Toggle)] = "True";

        await EventuallyAsync(() => host.Toggles.GetToggleAsync(Toggle, fallback: false));
        host.Status.Problem.Should().Contain("no SignalR connection");
        host.Status.PollInterval.Should().Be(TimeSpan.FromMilliseconds(200));
        server.HttpCalls.Should().OnlyContain(x => x == "set", "a poll reads every value in one call");
    }

    [Fact]
    public async Task A_refused_key_is_named_as_the_problem()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync(withHub: false);
        server.StatusCode = StatusCodes.Status401Unauthorized;
        using var host = await StartHostAsync(server);

        await Eventually(() => host.Status.Problem == "Quilt4Net answered 401 Unauthorized.");

        host.Status.Delivery.Should().Be(ConfigurationDelivery.Polling);
    }

    [Fact]
    public async Task A_connection_that_brings_no_values_does_not_count_as_live()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        server.AnswersSubscriptions = false;
        using var host = await StartHostAsync(server);

        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Polling);

        await Eventually(() => host.Status.Problem?.Contains("has not sent any values") == true);
    }

    [Fact]
    public async Task When_the_server_stops_pushing_the_reason_is_shown_and_a_new_subscription_is_tried()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);

        server.AnswersSubscriptions = false;
        await server.EndAsync("The API key has been disabled.");
        await Eventually(() => host.Status is { Delivery: ConfigurationDelivery.Polling, Problem: "The API key has been disabled." });

        server.AnswersSubscriptions = true;
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);
    }

    [Fact]
    public async Task Stopping_the_host_is_not_reported_as_a_lost_connection()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server);
        await Eventually(() => host.Status.Delivery == ConfigurationDelivery.Live);

        await host.StopAsync();

        host.Status.Delivery.Should().Be(ConfigurationDelivery.Live);
    }

    [Fact]
    public async Task Without_an_api_key_no_connection_is_tried()
    {
        await using var server = await FakeQuilt4NetServer.StartAsync();
        using var host = await StartHostAsync(server, apiKey: null);

        host.Status.Delivery.Should().Be(ConfigurationDelivery.NoApiKey);
        host.Services.GetServices<IHostedService>().Should().NotContain(x => x.GetType().Assembly == typeof(LiveConfigurationRegistration).Assembly);
    }

    [Fact]
    public void Registered_before_remote_configuration_it_says_what_is_missing()
    {
        var register = () => new ServiceCollection().AddQuilt4NetLiveConfiguration(null);

        register.Should().Throw<InvalidOperationException>().WithMessage("*AddQuilt4NetRemoteConfiguration*");
    }

    private static async Task<RunningHost> StartHostAsync(FakeQuilt4NetServer server, string apiKey = "test-key")
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.AddQuilt4NetRemoteConfiguration(o =>
        {
            o.Quilt4NetAddress = server.Address;
            o.ApiKey = apiKey;
            o.UsageReportInterval = TimeSpan.Zero;
        });
        builder.AddQuilt4NetLiveConfiguration(o =>
        {
            o.PollInterval = TimeSpan.FromMilliseconds(200);
            o.ConnectTimeout = TimeSpan.FromSeconds(2);
        });
        var host = builder.Build();
        await host.StartAsync();
        return new RunningHost(host);
    }

    private static Task Eventually(Func<bool> condition) => EventuallyAsync(() => new ValueTask<bool>(condition()));

    private static async Task EventuallyAsync(Func<ValueTask<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            (DateTime.UtcNow < deadline).Should().BeTrue("the condition should have come true within 30 seconds");
            await Task.Delay(20);
        }
    }

    private sealed class RunningHost(IHost host) : IDisposable
    {
        public IServiceProvider Services => host.Services;
        public ConfigurationDeliveryStatus Status => host.Services.GetRequiredService<IConfigurationDeliveryService>().Status;
        public IFeatureToggleService Toggles => host.Services.GetRequiredService<IFeatureToggleService>();
        public Task StopAsync() => host.StopAsync();
        public void Dispose() => host.Dispose();
    }
}
