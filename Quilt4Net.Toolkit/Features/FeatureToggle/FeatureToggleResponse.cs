namespace Quilt4Net.Toolkit.Features.FeatureToggle;

public record FeatureToggleResponse
{
    /// <summary>
    /// Value of the feature toggle.
    /// </summary>
    public required string Value { get; init; }

    /// <summary>
    /// After this time the client will automatically check for new values.
    /// </summary>
    public required DateTime ValidTo { get; init; }

    /// <summary>
    /// When the server started reading, by its own clock. Of two answers for the same key the one read
    /// later is right, whichever arrives first. Null from a server that predates it.
    /// </summary>
    public DateTime? ResolvedUtc { get; init; }
}