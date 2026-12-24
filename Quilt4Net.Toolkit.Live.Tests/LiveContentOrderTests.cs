using AwesomeAssertions;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Quilt4Net.Toolkit.Features.Content;
using Tharga.Communication.Client;
using Tharga.Communication.Client.Communication;
using Tharga.Communication.Contract;
using Xunit;

namespace Quilt4Net.Toolkit.Live.Tests;

/// <summary>Messages are handled in parallel, so they can be handled in another order than they were sent.</summary>
public class LiveContentOrderTests
{
    private static readonly DateTime Noon = DateTime.UtcNow.Date.AddHours(12);

    [Fact]
    public void A_start_handled_after_the_end_that_followed_it_does_not_make_the_host_live()
    {
        using var live = Create(out var delivery);

        live.End(Ended(Noon.AddSeconds(1)));
        live.Start(Started(Noon));

        delivery.Status.Delivery.Should().Be(ContentDelivery.Periodic);
        delivery.Status.Problem.Should().Be("Ended.");
    }

    [Fact]
    public void An_end_handled_after_the_start_that_followed_it_is_ignored()
    {
        using var live = Create(out var delivery);

        live.Start(Started(Noon.AddSeconds(1)));
        live.End(Ended(Noon));

        delivery.Status.Delivery.Should().Be(ContentDelivery.Live);
    }

    [Fact]
    public void Started_again_after_an_end_the_host_is_live()
    {
        using var live = Create(out var delivery);
        live.Start(Started(Noon));
        live.End(Ended(Noon.AddSeconds(1)));

        live.Start(Started(Noon.AddSeconds(2)));

        delivery.Status.Delivery.Should().Be(ContentDelivery.Live);
        delivery.Status.Problem.Should().BeNull();
    }

    private static ContentSubscriptionStarted Started(DateTime utc) => new() { Sets = [], StartedUtc = utc };
    private static ContentSubscriptionEnded Ended(DateTime utc) => new() { Reason = "Ended.", EndedUtc = utc };

    private static LiveContentService Create(out ContentDeliveryService delivery)
    {
        var options = Options.Create(new ContentOptions { ApiKey = "test-key" });
        delivery = new ContentDeliveryService(options, NullLogger<ContentDeliveryService>.Instance);
        return new LiveContentService(new Client(), new Connection(), new Store(), delivery, Options.Create(new LiveContentOptions()), options, NullLogger<LiveContentService>.Instance);
    }

    private sealed class Connection : ISignalRHostedService
    {
        public event EventHandler<HubConnectionStateChangedEventArgs> HubConnectionStateChangedEvent { add { } remove { } }
        public HubConnectionState State => HubConnectionState.Connected;
        public Task SendAsync(string methodName, object payload) => Task.CompletedTask;
    }

    private sealed class Client : IClientCommunication
    {
        public event EventHandler<SubscriptionStateChanged> SubscriptionChanged { add { } remove { } }
        public bool IsConnected => true;
        public Task PostAsync<T>(T message) => Task.CompletedTask;
        public Task<TResponse> SendMessage<TRequest, TResponse>(TRequest message, TimeSpan? timeout = null) => throw new NotSupportedException();
        public bool HasSubscribers<T>(string key = null) => false;
        public Task<bool> PostIfSubscribedAsync<T>(T message, string key = null) => Task.FromResult(false);
    }

    private sealed class Store : IContentStore
    {
        public event EventHandler SubscriptionChanged { add { } remove { } }
        public ContentSubscription Subscription => new() { Environment = "Production", Sets = [] };
        public void Apply(ContentUpdate update) { }
        public Task<string> ReloadAsync(IReadOnlyCollection<ContentSetStarted> sets, CancellationToken cancellationToken) => Task.FromResult<string>(null);
    }
}
