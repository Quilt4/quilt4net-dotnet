namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>One language's text of a document version, without the text itself: what a version list shows.</summary>
public sealed record DocumentTextInfoDto
{
    /// <summary>The language the text is written in.</summary>
    public DocumentLanguageDto Language { get; init; }

    /// <summary>The text's title in its language, such as "Allmänna villkor", or <c>null</c>.</summary>
    public string Title { get; init; }

    /// <summary>What the content is, such as <c>text/markdown</c>; see <see cref="DocumentFormats"/>.</summary>
    public string Format { get; init; }

    /// <summary>MD5 of the content's UTF-8 bytes, as lower-case hex.</summary>
    public string Md5 { get; init; }

    /// <summary>SHA-256 of the content's UTF-8 bytes, as lower-case hex.</summary>
    public string Sha256 { get; init; }

    /// <summary>
    /// When this text was written. A language added to a version after it was published has a later time
    /// than the version's publish date, so a reader can tell it was not there from the start.
    /// </summary>
    public DateTime AddedUtc { get; init; }
}
