using System.Globalization;
using System.Text.RegularExpressions;

namespace ChilliCream.Build.Cache.EndToEnd;

/// <summary>
/// The result of one <c>dotnet</c> run in a <see cref="BuildWorkspace"/>: exit code, standard
/// output and error, the plugin's end-of-build summary when it ran, how many times the C#
/// compiler was invoked, how many files MSBuild copied or hard-linked, and how many of those it
/// hard-linked.
/// </summary>
internal sealed partial record BuildOutcome(int ExitCode, string Output, CacheSummary? Summary, int CompilerRuns, int CopiedFiles, int HardLinkedCopies)
{
    public CacheSummary RequireSummary()
        => Summary ?? throw new Xunit.Sdk.XunitException($"The build printed no cache summary (exit {ExitCode}):\n{Output}");

    /// <summary>
    /// Asserts the summary counts, showing the build output when they differ.
    /// </summary>
    public void AssertCounts(int? hits = null, int? misses = null, int? stored = null)
    {
        var summary = RequireSummary();
        if ((hits is not null && summary.Hits != hits) || (misses is not null && summary.Misses != misses) || (stored is not null && summary.Stored != stored))
        {
            throw new Xunit.Sdk.XunitException($"Expected hits={hits}, misses={misses}, stored={stored}; got {summary}. Output:\n{Output}");
        }
    }

    public IReadOnlyList<string> VerifyFindings
        => Output.Split('\n').Where(line => line.Contains("ChilliCream.Build.Cache: verify:", StringComparison.Ordinal) && line.Contains("differs from its entry", StringComparison.Ordinal)).ToArray();

    /// <summary>
    /// Asserts how often the compiler ran, showing the compiler command lines when it differs.
    /// </summary>
    public void AssertCompilerRuns(int expected)
    {
        if (CompilerRuns != expected)
        {
            var lines = Output.Split('\n').Where(line => CompilerPattern().IsMatch(line)).Select(line => line.Trim()[..Math.Min(line.Trim().Length, 300)]);
            throw new Xunit.Sdk.XunitException($"Expected {expected} compiler runs, got {CompilerRuns}:\n{string.Join('\n', lines)}");
        }
    }

    /// <summary>
    /// Asserts how many files MSBuild copied or hard-linked, showing them when it differs.
    /// </summary>
    public void AssertCopiedFiles(int expected)
    {
        if (CopiedFiles != expected)
        {
            var lines = Output.Split('\n').Where(line => CopyPattern().IsMatch(line)).Select(line => line.Trim()[..Math.Min(line.Trim().Length, 300)]);
            throw new Xunit.Sdk.XunitException($"Expected {expected} copied files, got {CopiedFiles}:\n{string.Join('\n', lines)}");
        }
    }

    public static BuildOutcome Parse(int exitCode, string output)
    {
        var match = SummaryPattern().Match(output);
        var summary = match.Success
            ? new CacheSummary(
                Hits: Count(match, "hits"),
                LinkedFiles: Count(match, "linked"),
                Misses: Count(match, "misses"),
                NotCacheable: Count(match, "notCacheable"),
                Stored: Count(match, "stored"),
                Verified: Count(match, "verified"),
                Uncacheable: Count(match, "uncacheable"),
                Failed: Count(match, "failed"),
                Unfinished: Count(match, "unfinished"))
            : null;
        return new BuildOutcome(
            exitCode,
            output,
            summary,
            CompilerPattern().Matches(output).Count,
            CopyPattern().Matches(output).Count,
            HardLinkPattern().Matches(output).Count);
    }

    private static int Count(Match match, string group)
        => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(
        @"ChilliCream\.Build\.Cache: (?<hits>\d+) hits \([^,]*, (?<linked>\d+) files linked\), (?<misses>\d+) misses, (?<notCacheable>\d+) requests not cacheable\. "
        + @"Misses: (?<stored>\d+) stored \([^)]*\), (?<verified>\d+) verified, (?<uncacheable>\d+) uncacheable, (?<failed>\d+) failed, (?<unfinished>\d+) unfinished\.")]
    private static partial Regex SummaryPattern();

    [GeneratedRegex(@"Roslyn[/\\]bincore[/\\]csc(\.dll|\.exe)?""? /noconfig")]
    private static partial Regex CompilerPattern();

    [GeneratedRegex(@"Copying file from ""|Creating hard link to copy ""|Creating symbolic link to copy """)]
    private static partial Regex CopyPattern();

    [GeneratedRegex(@"Creating hard link to copy """)]
    private static partial Regex HardLinkPattern();
}

/// <summary>
/// The counts of the plugin's end-of-build summary.
/// </summary>
internal sealed record CacheSummary(int Hits, int LinkedFiles, int Misses, int NotCacheable, int Stored, int Verified, int Uncacheable, int Failed, int Unfinished);
