namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>A single resolved entry within a <see cref="GetResolvedConfigurationResponse"/>.</summary>
public record ResolvedConfigurationItem
{
    /// <summary>Feature toggle or configuration key.</summary>
    public required string Key { get; init; }

    /// <summary>The resolved value, as the single-key read would return it.</summary>
    public required string Value { get; init; }

    /// <summary>
    /// When this entry expires. Per entry rather than shared, because a toggle can carry a lifetime of
    /// its own: a kill switch set to 30 seconds must not be held for the set's ten minutes.
    /// </summary>
    public required DateTime ValidTo { get; init; }
}
