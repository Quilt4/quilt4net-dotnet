namespace Quilt4Net.Toolkit.Features.Content;

/// <summary>
/// Says how content changes reach this application, and which keys changed. Registered by
/// <c>AddQuilt4NetContent</c>.
/// </summary>
public interface IContentDeliveryService
{
    /// <summary>How changes reach the application right now.</summary>
    ContentDeliveryStatus Status { get; }

    /// <summary>Raised when <see cref="Status"/> changes. May be raised on any thread.</summary>
    event EventHandler StatusChanged;

    /// <summary>
    /// Raised when content arrived and some of it differs from before, so a page that shows it can render
    /// again. May be raised on any thread.
    /// </summary>
    event EventHandler<ContentChangedEventArgs> ContentChanged;
}

/// <summary>The keys of one application and language whose content changed.</summary>
public class ContentChangedEventArgs(string application, Guid languageKey, IReadOnlySet<string> keys) : EventArgs
{
    /// <summary>The application the content was resolved for. Empty means shared.</summary>
    public string Application { get; } = application;

    /// <summary>The language that was asked for, which the text may be a fallback from.</summary>
    public Guid LanguageKey { get; } = languageKey;

    /// <summary>The keys that have another text than before, or none any more.</summary>
    public IReadOnlySet<string> Keys { get; } = keys;
}
