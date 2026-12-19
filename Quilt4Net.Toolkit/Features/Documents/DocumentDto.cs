namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// One document version's text in one language, as a reader gets it: the content, its format and its
/// checksums. The server stores the content verbatim and never renders it.
/// </summary>
public sealed record DocumentDto
{
    /// <summary>The application the document belongs to.</summary>
    public string Application { get; init; }

    /// <summary>The document's name, such as <c>toc</c> or <c>dpa</c>.</summary>
    public string Name { get; init; }

    /// <summary>The version, as it was published.</summary>
    public string Version { get; init; }

    /// <summary>Where the version stands. Reads return only published versions.</summary>
    public DocumentStatus Status { get; init; }

    /// <summary>When the version is, or was, published; <c>null</c> for a draft.</summary>
    public DateTime? PublishedUtc { get; init; }

    /// <summary>The language of <see cref="Content"/>: the one asked for, or the default language when the version has no text in it.</summary>
    public DocumentLanguageDto Language { get; init; }

    /// <summary>
    /// <c>true</c> when the version has no text in the language asked for and this is the default
    /// language's text instead. A reader that must show a user the text in their own language checks this.
    /// </summary>
    public bool IsFallback { get; init; }

    /// <summary>Every language the version is written in.</summary>
    public IReadOnlyList<DocumentLanguageDto> Languages { get; init; } = [];

    /// <summary>The text's title in its language, or <c>null</c>.</summary>
    public string Title { get; init; }

    /// <summary>What <see cref="Content"/> is, such as <c>text/markdown</c>; see <see cref="DocumentFormats"/>.</summary>
    public string Format { get; init; }

    /// <summary>The text, exactly as it was published.</summary>
    public string Content { get; init; }

    /// <summary>MD5 of <see cref="Content"/>'s UTF-8 bytes, as lower-case hex.</summary>
    public string Md5 { get; init; }

    /// <summary>SHA-256 of <see cref="Content"/>'s UTF-8 bytes, as lower-case hex.</summary>
    public string Sha256 { get; init; }

    /// <summary>When this text was written; see <see cref="DocumentTextInfoDto.AddedUtc"/>.</summary>
    public DateTime AddedUtc { get; init; }

    /// <summary>
    /// <c>true</c> when <see cref="Content"/> hashes to <see cref="Sha256"/>, and to <see cref="Md5"/>
    /// too outside the browser: the text arrived as it was published.
    /// </summary>
    public bool IsIntact()
    {
        if (Content == null || !string.Equals(DocumentChecksums.Sha256(Content), Sha256, StringComparison.OrdinalIgnoreCase)) return false;

        // .NET has no MD5 in the browser; SHA-256 is the stronger of the two and has already matched.
        return OperatingSystem.IsBrowser() || string.Equals(DocumentChecksums.Md5(Content), Md5, StringComparison.OrdinalIgnoreCase);
    }
}
