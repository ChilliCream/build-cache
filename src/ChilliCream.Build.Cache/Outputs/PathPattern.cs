using System.Text;
using System.Text.RegularExpressions;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// A glob over repository-relative paths with forward slashes.
/// </summary>
/// <remarks>
/// <c>**</c> matches any number of directories, <c>*</c> any characters except <c>/</c>, and
/// <c>?</c> one such character. A pattern without <c>/</c> matches the file name at any depth,
/// so <c>*.AssemblyReference.cache</c> matches that file in every project.
/// </remarks>
internal sealed class PathPattern
{
    private readonly Regex _regex;

    public PathPattern(string pattern)
    {
        Pattern = pattern;
        var normalized = pattern.Replace('\\', '/').TrimStart('/');
        if (!normalized.Contains('/', StringComparison.Ordinal))
        {
            normalized = "**/" + normalized;
        }

        _regex = new Regex(ToRegex(normalized), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    }

    public string Pattern { get; }

    public bool IsMatch(string relativePath) => _regex.IsMatch(relativePath.Replace('\\', '/'));

    /// <summary>
    /// Returns whether <paramref name="relativePath"/> matches any of <paramref name="patterns"/>.
    /// </summary>
    public static bool MatchesAny(IEnumerable<PathPattern> patterns, string relativePath)
        => patterns.Any(pattern => pattern.IsMatch(relativePath));

    private static string ToRegex(string pattern)
    {
        var builder = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                // "**/" matches zero or more directories; a trailing "**" matches everything below.
                if (i + 2 < pattern.Length && pattern[i + 2] == '/')
                {
                    builder.Append("(?:.*/)?");
                    i += 2;
                }
                else
                {
                    builder.Append(".*");
                    i++;
                }
            }
            else if (c == '*')
            {
                builder.Append("[^/]*");
            }
            else if (c == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(pattern[i..(i + 1)]));
            }
        }

        return builder.Append('$').ToString();
    }
}
