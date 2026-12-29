namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>
/// A local cache entry. Distinct from the wire DTO <c>GetContentResponse</c> because the cache also
/// holds negative entries — the caller's default written after a 404, a timeout or an error, so the
/// key isn't re-requested (and re-logged) on every render.
/// </summary>
/// <remarks>
/// <see cref="IsDefault"/> is what stops a negative entry being reported as a genuine cache hit on
/// the next read. Without it, an unseeded key looks identical to real server content from the
/// second render onwards — which would make the source indicator lie in exactly the case it exists
/// to diagnose.
/// </remarks>
internal record CachedContent
{
    /// <summary>The cached value.</summary>
    public required string Value { get; init; }

    /// <summary>When this entry stops being fresh.</summary>
    public required DateTime ValidTo { get; init; }

    /// <summary>True when this entry holds a fallback default rather than a value from the server.</summary>
    public bool IsDefault { get; init; }

    /// <summary>
    /// Fallback metadata as reported by the server for this value, carried so a <b>cache hit</b>
    /// reports the same provenance as the fetch that filled it. Without this the indicator would
    /// flicker between informative and blank as entries moved in and out of cache.
    /// </summary>
    public Guid? ServedLanguageKey { get; init; }

    /// <inheritdoc cref="ServedLanguageKey"/>
    public ContentFallbackReason FallbackReason { get; init; }

    /// <inheritdoc cref="ServedLanguageKey"/>
    public bool IsStageFallback { get; init; }

    /// <summary>
    /// True for the answer to a read of this key alone, which carried the caller's translations. False for a
    /// value that was loaded in bulk or pushed, where the server was never told of them.
    /// </summary>
    public bool ReadByKey { get; init; }

    /// <summary>When the server started reading the value, by its clock. Null for a default, and from an older server.</summary>
    public DateTime? ResolvedUtc { get; init; }
}
