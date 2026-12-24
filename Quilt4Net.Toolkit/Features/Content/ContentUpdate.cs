using Quilt4Net.Toolkit.Features.FeatureToggle;

namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>The keys of one set that changed, pushed by the server.</summary>
/// <remarks>
/// Only the changed keys, where feature toggles send the whole set: a team has a handful of toggles but can
/// have thousands of content keys in each language.
/// </remarks>
public record ContentUpdate : ContentSet
{
    /// <summary>The values, resolved and rendered as a read returns them.</summary>
    public required ContentItem[] Items { get; init; }

    /// <summary>The keys that no longer resolve to anything, so the host's own default applies again.</summary>
    public string[] RemovedKeys { get; init; } = [];

    /// <summary>Cache expiry shared by every entry in <see cref="Items"/>.</summary>
    public required DateTime ValidTo { get; init; }

    /// <summary>
    /// When the server started reading, by its own clock. Of two answers for the same key the one read
    /// later is right, whichever arrives first.
    /// </summary>
    public required DateTime ResolvedUtc { get; init; }
}

/// <summary>Too much changed to send key by key, so the host loads its content again.</summary>
public record ContentReload
{
    /// <summary>When it changed, by the server's clock. Content loaded later already has it.</summary>
    public required DateTime ChangedUtc { get; init; }

    /// <summary>Load at a random moment within this time, so that all hosts do not load at once.</summary>
    public TimeSpan Within { get; init; }
}
