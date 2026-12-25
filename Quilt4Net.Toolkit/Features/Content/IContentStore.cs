namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>The content held in memory, as the live connection feeds and refreshes it.</summary>
internal interface IContentStore
{
    /// <summary>What the host reads: its environment, and the applications and languages read so far.</summary>
    ContentSubscription Subscription { get; }

    /// <summary>Raised when the host reads an application and language it had not read before.</summary>
    event EventHandler SubscriptionChanged;

    /// <summary>Takes pushed changes into use.</summary>
    void Apply(ContentUpdate update);

    /// <summary>
    /// Loads the sets again that were last loaded before their <see cref="ContentSetStarted.SinceUtc"/>.
    /// Returns what went wrong, or null.
    /// </summary>
    Task<string> ReloadAsync(IReadOnlyCollection<ContentSetStarted> sets, CancellationToken cancellationToken);
}
