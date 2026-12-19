using System.Text.Json.Serialization;

namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>Where a document version stands. Reads return only <see cref="Published"/> versions.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DocumentStatus
{
    /// <summary>Not published. Its texts can still change.</summary>
    Draft,

    /// <summary>Published with a date that has not come yet. It becomes the latest version on that date.</summary>
    Scheduled,

    /// <summary>Published, with a date that has passed. Its texts are frozen.</summary>
    Published
}
