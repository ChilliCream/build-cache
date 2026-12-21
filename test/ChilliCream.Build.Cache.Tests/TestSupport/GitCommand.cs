using System.Diagnostics;

namespace ChilliCream.Build.Cache.TestSupport;

/// <summary>
/// Runs git for test setup. Commits use a fixed identity so no global git configuration is needed.
/// </summary>
internal static class GitCommand
{
    public static void Run(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error.GetAwaiter().GetResult()}");
        }
    }

    /// <summary>
    /// Runs git and returns what it printed.
    /// </summary>
    public static string Read(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Trim();
    }

    /// <summary>
    /// Initializes a repository with one commit, so worktrees can be added.
    /// </summary>
    public static void InitWithCommit(string directory)
    {
        Run(directory, "init", "--quiet", "--initial-branch=main");

        // Git for Windows turns on core.autocrlf system-wide. Tests write LF files, so a worktree
        // checkout would get different bytes than the files the test wrote; keep checkouts exact.
        Run(directory, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(directory, "README.md"), "test");
        Run(directory, "add", "README.md");
        Run(directory, "commit", "--quiet", "-m", "initial");
    }
}
