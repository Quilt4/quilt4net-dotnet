using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Xunit;

namespace Quilt4Net.Toolkit.Tests;

public class TestListenerTests
{
    [Fact]
    public void Listeners_started_at_the_same_time_each_get_a_port_of_their_own()
    {
        var started = new (HttpListener Listener, string Prefix)[200];
        try
        {
            Parallel.For(0, started.Length, i =>
            {
                var listener = TestListener.Start(out var prefix);
                started[i] = (listener, prefix);
            });

            started.Should().OnlyContain(x => x.Listener.IsListening);
            started.Select(x => x.Prefix).Should().OnlyHaveUniqueItems();
        }
        finally
        {
            foreach (var (listener, _) in started) listener?.Close();
        }
    }

    [Fact]
    public async Task Nothing_answers_on_an_unused_port()
    {
        using var client = new TcpClient();

        var connect = async () => await client.ConnectAsync(IPAddress.Loopback, TestListener.UnusedPort());

        await connect.Should().ThrowAsync<SocketException>();
    }
}
