namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>The values held in memory, as the live connection feeds and refreshes them.</summary>
internal interface IConfigurationStore
{
    /// <summary>What the host reads: its environment, its version and the applications read so far.</summary>
    ConfigurationSubscription Subscription { get; }

    /// <summary>Raised when the host reads values for an application it had not read before.</summary>
    event EventHandler SubscriptionChanged;

    /// <summary>Takes a pushed set into use.</summary>
    void Apply(ConfigurationSnapshot snapshot);

    /// <summary>Reads every application's set again. Returns what went wrong, or null.</summary>
    Task<string> ReloadAsync(CancellationToken cancellationToken);
}
