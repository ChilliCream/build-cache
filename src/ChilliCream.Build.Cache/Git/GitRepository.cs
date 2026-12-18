using System.Diagnostics;
using System.Text;

namespace ChilliCream.Build.Cache.Git;

/// <summary>
/// The git work tree that contains the build, found by walking up from a directory.
/// </summary>
/// <param name="WorkTreeRoot">The work tree root, without a trailing separator.</param>
/// <param name="GitDirectory">The git directory of this work tree (<c>.git</c>, or <c>.git/worktrees/name</c> for a linked worktree).</param>
/// <param name="CommonDirectory">The git directory shared by all worktrees of the clone.</param>
internal sealed record GitRepository(string WorkTreeRoot, string GitDirectory, string CommonDirectory)
{
    private const string GitDirPrefix = "gitdir:";

    /// <summary>
    /// Finds the work tree containing <paramref name="startDirectory"/>, or returns
    /// <see langword="null"/> when there is none or its <c>.git</c> file is malformed.
    /// </summary>
    public static GitRepository? Discover(string startDirectory)
    {
        for (var directory = new DirectoryInfo(Path.GetFullPath(startDirectory)); directory is not null; directory = directory.Parent)
        {
            var dotGit = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(dotGit))
            {
                return new GitRepository(Trim(directory.FullName), dotGit, ResolveCommonDirectory(dotGit));
            }

            if (File.Exists(dotGit))
            {
                var gitDirectory = ReadGitDirFile(dotGit, directory.FullName);
                return gitDirectory is null
                    ? null
                    : new GitRepository(Trim(directory.FullName), gitDirectory, ResolveCommonDirectory(gitDirectory));
            }
        }

        return null;
    }

    /// <summary>
    /// Lists the files git sees in the work tree: tracked files and untracked files that are not
    /// ignored, as paths relative to the work tree root with forward slashes.
    /// </summary>
    /// <exception cref="GitException">git could not be started or failed.</exception>
    public IReadOnlyList<string> ListFiles(CancellationToken cancellationToken)
    {
        var output = Run(["ls-files", "-z", "--cached", "--others", "--exclude-standard"], cancellationToken);

        var files = new List<string>();
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // Nested repositories (for example worktrees inside the work tree) are listed as "dir/".
            if (!entry.EndsWith('/'))
            {
                files.Add(entry);
            }
        }

        return files;
    }

    /// <summary>
    /// Returns the commit <c>HEAD</c> points to, or <see langword="null"/> in a repository without
    /// commits.
    /// </summary>
    public string? GetHeadCommit(CancellationToken cancellationToken)
    {
        try
        {
            return Run(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken).Trim();
        }
        catch (GitException)
        {
            return null;
        }
    }

    private string Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = WorkTreeRoot
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(WorkTreeRoot);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new GitException("git could not be started.");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new GitException($"git could not be started: {exception.Message}", exception);
        }

        using (process)
        using (cancellationToken.Register(() => TryKill(process)))
        {
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            cancellationToken.ThrowIfCancellationRequested();

            if (process.ExitCode != 0)
            {
                throw new GitException(
                    $"git {string.Join(' ', arguments)} exited with code {process.ExitCode}: {errorTask.GetAwaiter().GetResult().Trim()}");
            }

            return output;
        }
    }

    private static string? ReadGitDirFile(string dotGitFile, string workTreeRoot)
    {
        foreach (var line in File.ReadLines(dotGitFile))
        {
            if (line.StartsWith(GitDirPrefix, StringComparison.Ordinal))
            {
                var path = line[GitDirPrefix.Length..].Trim();
                return path.Length == 0 ? null : Path.GetFullPath(Path.Combine(workTreeRoot, path));
            }
        }

        return null;
    }

    private static string ResolveCommonDirectory(string gitDirectory)
    {
        var commonDirFile = Path.Combine(gitDirectory, "commondir");
        if (!File.Exists(commonDirFile))
        {
            return Trim(gitDirectory);
        }

        var relative = File.ReadAllText(commonDirFile).Trim();
        return relative.Length == 0 ? Trim(gitDirectory) : Trim(Path.GetFullPath(Path.Combine(gitDirectory, relative)));
    }

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process already exited.
        }
    }
}
