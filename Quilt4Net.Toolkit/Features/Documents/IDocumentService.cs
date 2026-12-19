namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// Reads an application's documents from Quilt4Net.Server: named texts such as its terms and conditions
/// (<c>toc</c>) or its data processing agreement (<c>dpa</c>), in versions and languages, each text with
/// its checksums. This is the reading half; texts are written and published over REST or MCP with a key
/// that holds <c>document:manage</c>, which needs no NuGet dependency.
/// </summary>
/// <remarks>
/// <para>
/// The typical use is "show the user the current terms and remember which text they accepted": read
/// <see cref="GetLatestAsync"/>, show <see cref="DocumentDto.Content"/>, and store
/// <see cref="DocumentDto.Version"/> and <see cref="DocumentDto.Sha256"/> with the acceptance. A version
/// published later is a new version, never a changed text, so that pair keeps proving what was shown.
/// </para>
/// <para>
/// Reads see published versions only. Like the other readers, a failure degrades to <c>null</c> or an
/// empty list and is logged, rather than thrown into a page.
/// </para>
/// </remarks>
public interface IDocumentService
{
    /// <summary>
    /// The latest published version of a document: the one whose publish date is the most recent that
    /// has passed. Returns <c>null</c> when the document has no published version, when the name is not
    /// valid, or when the server cannot be reached.
    /// </summary>
    /// <param name="name">The document's name, such as <c>toc</c>: lower-case letters, digits and hyphens.</param>
    /// <param name="language">The language, as a code such as <c>sv</c> or the team's language key;
    /// <c>null</c> for the team's default language. A version without a text in it returns the default
    /// language's text, with <see cref="DocumentDto.IsFallback"/> set.</param>
    /// <param name="application">Optional application override; <c>null</c> uses the toolkit's configured application name.</param>
    /// <param name="cancellationToken">Cancels the call. The configured HTTP timeout still applies.</param>
    Task<DocumentDto> GetLatestAsync(string name, string language = null, string application = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// One published version of a document. Returns <c>null</c> when that version is not published, when
    /// the name or version is not valid, or when the server cannot be reached.
    /// </summary>
    /// <param name="name">The document's name, such as <c>toc</c>.</param>
    /// <param name="version">The version, as it was published, such as <c>3</c> or <c>2026-01</c>.</param>
    /// <param name="language">As for <see cref="GetLatestAsync"/>.</param>
    /// <param name="application">Optional application override; <c>null</c> uses the toolkit's configured application name.</param>
    /// <param name="cancellationToken">Cancels the call. The configured HTTP timeout still applies.</param>
    Task<DocumentDto> GetVersionAsync(string name, string version, string language = null, string application = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// A document's published versions, newest first, each with its languages and their checksums. Never
    /// null: a document with none, a name that is not valid and a server that did not answer all come back empty.
    /// </summary>
    /// <param name="name">The document's name, such as <c>toc</c>.</param>
    /// <param name="application">Optional application override; <c>null</c> uses the toolkit's configured application name.</param>
    /// <param name="cancellationToken">Cancels the call. The configured HTTP timeout still applies.</param>
    Task<IReadOnlyList<DocumentVersionDto>> GetVersionsAsync(string name, string application = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The application's documents, each with its latest published version. Never null.
    /// </summary>
    /// <param name="application">Optional application override; <c>null</c> uses the toolkit's configured application name.</param>
    /// <param name="cancellationToken">Cancels the call. The configured HTTP timeout still applies.</param>
    Task<IReadOnlyList<DocumentSummaryDto>> GetDocumentsAsync(string application = null, CancellationToken cancellationToken = default);
}
