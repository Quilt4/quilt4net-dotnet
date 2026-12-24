namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>The content of one application in one language, which is what a host loads and has pushed.</summary>
public record ContentSet
{
    /// <summary>The application the content is resolved for. Empty means shared, as on the single-key read.</summary>
    public required string Application { get; init; }

    /// <summary>The language. <c>Guid.Empty</c> is the default language.</summary>
    public required Guid LanguageKey { get; init; }
}

/// <summary>
/// The content a connected host wants pushed. The server answers with <see cref="ContentSubscriptionStarted"/>
/// and then sends every change. A later subscription replaces the earlier one.
/// </summary>
public record ContentSubscription
{
    /// <summary>The environment the host runs in, which decides the stage it reads.</summary>
    public required string Environment { get; init; }

    /// <summary>What the host holds in memory. Empty until it has read something.</summary>
    public required ContentSet[] Sets { get; init; }

    /// <summary>The lifetime the host asks for. Omitted means the server default.</summary>
    public TimeSpan? Ttl { get; init; }
}

/// <summary>The server pushes changes to these sets from now on.</summary>
public record ContentSubscriptionStarted
{
    /// <summary>The sets, each with the time its changes are pushed from.</summary>
    public required ContentSetStarted[] Sets { get; init; }

    /// <summary>When the server took the subscription, by its own clock. Messages may be handled in another order than they were sent.</summary>
    public required DateTime StartedUtc { get; init; }
}

/// <summary>From when changes to a set are pushed. Content loaded before that may have missed one.</summary>
public record ContentSetStarted : ContentSet
{
    /// <summary>
    /// The time, by the server's clock. A set that was in the previous subscription on the same connection
    /// keeps its time, so asking for one more language does not make the others load again.
    /// </summary>
    public required DateTime SinceUtc { get; init; }
}

/// <summary>The server stopped pushing content to this host, for example because its API key was disabled.</summary>
public record ContentSubscriptionEnded
{
    /// <summary>Why, in a sentence that can be shown to an operator.</summary>
    public required string Reason { get; init; }

    /// <summary>When it stopped, by the server's clock.</summary>
    public required DateTime EndedUtc { get; init; }
}
