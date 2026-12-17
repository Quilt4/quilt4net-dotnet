namespace Quilt4Net.Toolkit.Features.FeatureToggle;

/// <summary>
/// The feature toggles and configuration values a host has read since its last report. Sent in
/// batches, because a value served from the client's memory never reaches the server on its own, and
/// the server's <c>LastUsed</c> would otherwise say it is unused.
/// </summary>
public record ConfigurationUsageReport
{
    /// <summary>The environment the reads were made in.</summary>
    public required string Environment { get; init; }

    /// <summary>The host's version, for entries scoped to one.</summary>
    public string Version { get; init; }

    /// <summary>One entry per key and application, with the latest read.</summary>
    public required ConfigurationUsageItem[] Items { get; init; }
}

/// <summary>One key's use within a <see cref="ConfigurationUsageReport"/>.</summary>
public record ConfigurationUsageItem
{
    /// <summary>Feature toggle or configuration key.</summary>
    public required string Key { get; init; }

    /// <summary>The application the key was read for. Empty means shared, as on the single-key read.</summary>
    public required string Application { get; init; }

    /// <summary>The default the caller declared on its latest read, shown in the admin grid's Default column.</summary>
    public string DefaultValue { get; init; }

    /// <summary>When the key was last read.</summary>
    public required DateTime LastUsedUtc { get; init; }
}

/// <summary>What the server did with a <see cref="ConfigurationUsageReport"/>.</summary>
public record ConfigurationUsageResult
{
    /// <summary>Entries whose use was recorded.</summary>
    public required int Recorded { get; init; }

    /// <summary>
    /// Entries the server has no value for. A key is created by its single-key read, never by a usage
    /// report, so these are keys that read was not made for yet.
    /// </summary>
    public required int Unknown { get; init; }
}
