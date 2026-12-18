using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Everything a key depends on that is the same for all projects of one build.
/// </summary>
/// <param name="Files">The files git sees in the work tree.</param>
/// <param name="Hashes">The file hash cache.</param>
/// <param name="Properties">The filter for evaluated properties.</param>
/// <param name="Toolchain">The plugin build, the MSBuild version and the platform.</param>
/// <param name="Salt">The <c>Salt</c> setting.</param>
/// <param name="EnvironmentValues">The allowlisted environment variables and their values (<see langword="null"/> when unset).</param>
/// <param name="OutputRoots">The output folders of all projects in the graph.</param>
/// <param name="SourceRevision">
/// The commit <c>HEAD</c> points to. It is part of the key of every project that queries source
/// control during the build (<c>EnableSourceControlManagerQueries</c>), because the SDK writes
/// it into the assembly's informational version and the SourceLink data.
/// </param>
internal sealed record KeyContext(
    GitFileIndex Files,
    FileHashCache Hashes,
    PropertyFilter Properties,
    string Toolchain,
    string Salt,
    IReadOnlyList<KeyValuePair<string, string?>> EnvironmentValues,
    IReadOnlyList<string> OutputRoots,
    string? SourceRevision = null)
{
    /// <summary>Changes whenever the key layout changes, so old entries never match.</summary>
    public const int SchemaVersion = 1;

    public string RepositoryRoot => Files.WorkTreeRoot;
}
