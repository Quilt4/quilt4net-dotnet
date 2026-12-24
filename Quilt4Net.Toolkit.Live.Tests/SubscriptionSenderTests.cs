using AwesomeAssertions;
using Xunit;

namespace Quilt4Net.Toolkit.Live.Tests;

public class SubscriptionSenderTests
{
    [Fact]
    public async Task The_subscription_sent_last_is_the_current_one_even_when_the_first_is_slow()
    {
        var current = "first";
        var sent = new List<string>();
        var firstIsSent = new TaskCompletionSource();
        var sender = new SubscriptionSender<string>(() => current, async x =>
        {
            if (x == "first") await firstIsSent.Task;
            sent.Add(x);
        });

        var first = sender.SendAsync();
        current = "first and second";
        var second = sender.SendAsync();
        firstIsSent.SetResult();
        await Task.WhenAll(first, second);

        sent.Should().Equal("first", "first and second");
    }

    [Fact]
    public async Task A_failed_send_does_not_stop_the_next()
    {
        var fails = true;
        var sent = 0;
        var sender = new SubscriptionSender<string>(() => "all", _ =>
        {
            if (fails) throw new InvalidOperationException("Not connected.");
            sent++;
            return Task.CompletedTask;
        });
        var first = () => sender.SendAsync();
        await first.Should().ThrowAsync<InvalidOperationException>();
        fails = false;

        await sender.SendAsync();

        sent.Should().Be(1);
    }
}
