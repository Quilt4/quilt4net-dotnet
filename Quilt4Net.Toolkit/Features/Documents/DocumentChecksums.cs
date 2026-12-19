using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Quilt4Net.Toolkit.Features.Documents;

/// <summary>
/// The checksums a document text carries: MD5 and SHA-256 of its UTF-8 bytes, as lower-case hex. The
/// server computes them this way when a text is written, so a reader that keeps a hash can recompute it
/// from the content alone.
/// </summary>
/// <remarks>
/// MD5 shows that a text changed; it does not hold up against a deliberate forgery. SHA-256 does, and
/// is the one to keep as proof of which text a user accepted. .NET has no MD5 in the browser, so a
/// Blazor WebAssembly app checks SHA-256 only.
/// </remarks>
public static class DocumentChecksums
{
    /// <summary>MD5 of <paramref name="content"/>'s UTF-8 bytes, as lower-case hex. Not available in the browser.</summary>
    [UnsupportedOSPlatform("browser")]
    public static string Md5(string content) => Convert.ToHexStringLower(MD5.HashData(Bytes(content)));

    /// <summary>SHA-256 of <paramref name="content"/>'s UTF-8 bytes, as lower-case hex.</summary>
    public static string Sha256(string content) => Convert.ToHexStringLower(SHA256.HashData(Bytes(content)));

    private static byte[] Bytes(string content) => Encoding.UTF8.GetBytes(content ?? throw new ArgumentNullException(nameof(content)));
}
