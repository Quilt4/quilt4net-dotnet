namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>
/// What a connected host wants pushed. The server answers with one <see cref="ConfigurationSnapshot"/> per
/// application, and sends a new one when a value changes. A later subscription replaces the earlier one.
/// </summary>
public record ConfigurationSubscription
{
    /// <summary>The environment the host runs in.</summary>
    public required string Environment { get; init; }

    /// <summary>The host's version, for entries scoped to one.</summary>
    public string Version { get; init; }

    /// <summary>The applications the host reads values for. Empty means shared, as on the single-key read.</summary>
    public required string[] Applications { get; init; }

    /// <summary>Lifetime for entries that carry none of their own. Omitted means the server default.</summary>
    public TimeSpan? Ttl { get; init; }
}

/// <summary>The server stopped pushing to this host, for example because its API key was disabled.</summary>
public record ConfigurationSubscriptionEnded
{
    /// <summary>Why, in a sentence that can be shown to an operator.</summary>
    public required string Reason { get; init; }

    /// <summary>When it stopped, by the server's clock. A set resolved earlier may still arrive after this message.</summary>
    public required DateTime EndedUtc { get; init; }
}
