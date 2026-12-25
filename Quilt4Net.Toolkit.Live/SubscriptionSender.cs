namespace Quilt4Net.Toolkit.Live;

/// <summary>Sends what the host wants pushed, one message at a time.</summary>
/// <remarks>
/// The server keeps the subscription it received last. Sent from two threads at once, for a new connection and
/// a language read for the first time, the older one could arrive last and leave the new language out. So the
/// subscription is read when it is its turn, and the one sent last is always the current one.
/// </remarks>
internal sealed class SubscriptionSender<T>(Func<T> current, Func<T, Task> post)
{
    private readonly SemaphoreSlim _sending = new(1, 1);

    public async Task SendAsync()
    {
        await _sending.WaitAsync();
        try
        {
            await post(current());
        }
        finally
        {
            _sending.Release();
        }
    }
}
