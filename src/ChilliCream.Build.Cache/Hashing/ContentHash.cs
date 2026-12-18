using System.Security.Cryptography;
using System.Text;

namespace ChilliCream.Build.Cache.Hashing;

/// <summary>
/// SHA-256 helpers. Hashes are lowercase hexadecimal strings.
/// </summary>
internal static class ContentHash
{
    /// <summary>The hash recorded for a path that does not exist.</summary>
    public const string Missing = "missing";

    public static string OfFile(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1,
            FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static string OfText(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Returns a short, file-name-safe identifier for a string, such as a repository root path.
    /// </summary>
    public static string ShortId(string text) => OfText(text)[..16];
}
