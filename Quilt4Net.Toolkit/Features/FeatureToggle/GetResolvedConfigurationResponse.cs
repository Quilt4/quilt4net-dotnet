namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>
/// Bulk configuration response used by the hot-load. Carries every feature toggle and configuration
/// value resolved for one application + environment + version in one round-trip, so the client can
/// seed its cache without a call per key.
/// </summary>
public record GetResolvedConfigurationResponse
{
    /// <summary>The resolved entries, resolved exactly as the single-key read would resolve them.</summary>
    public required ResolvedConfigurationItem[] Items { get; init; }

    /// <summary>
    /// When the client should load the set again: the server's lifetime for entries that carry none of
    /// their own. An entry with its own lifetime says so in <see cref="ResolvedConfigurationItem.ValidTo"/>.
    /// </summary>
    public required DateTime ValidTo { get; init; }

    /// <summary>
    /// When the server started reading, by its own clock. Of two answers for the same key the one read
    /// later is right, whichever arrives first. Null from a server that predates it.
    /// </summary>
    public DateTime? ResolvedUtc { get; init; }
}
