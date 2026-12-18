using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Git;

public class GitRepositoryTests
{
    [Fact]
    public void Discover_Should_FindWorkTreeRoot_When_StartingInSubdirectory()
    {
        using var directory = new TestDirectory();
        GitCommand.Run(directory.Path, "init", "--quiet");
        var subdirectory = directory.Combine("src", "Lib");
        Directory.CreateDirectory(subdirectory);

        var repository = GitRepository.Discover(subdirectory);

        Assert.NotNull(repository);
        Assert.Equal(directory.Path, repository.WorkTreeRoot);
        Assert.Equal(directory.Combine(".git"), repository.GitDirectory);
        Assert.Equal(directory.Combine(".git"), repository.CommonDirectory);
    }

    [Fact]
    public void Discover_Should_ReturnNull_When_NoGitDirectoryExists()
    {
        using var directory = new TestDirectory();
        if (HasGitAncestor(directory.Path))
        {
            Assert.Skip("The temp directory is inside a git repository on this machine.");
        }

        Assert.Null(GitRepository.Discover(directory.Path));
    }

    [Fact]
    public void Discover_Should_ResolveCommonDirectory_When_InLinkedWorktree()
    {
        using var directory = new TestDirectory();
        var main = directory.Combine("main");
        Directory.CreateDirectory(main);
        GitCommand.InitWithCommit(main);
        var worktree = directory.Combine("feature");
        GitCommand.Run(main, "worktree", "add", "--quiet", worktree);

        var repository = GitRepository.Discover(worktree);

        Assert.NotNull(repository);
        Assert.Equal(worktree, repository.WorkTreeRoot);
        Assert.Equal(Path.Combine(main, ".git", "worktrees", "feature"), repository.GitDirectory);
        Assert.Equal(Path.Combine(main, ".git"), repository.CommonDirectory);
    }

    [Fact]
    public void Discover_Should_ReturnNull_When_GitFileHasNoGitDirLine()
    {
        using var directory = new TestDirectory();
        directory.Write(".git", "not a gitdir file");

        Assert.Null(GitRepository.Discover(directory.Path));
    }

    [Fact]
    public void ListFiles_Should_ReturnTrackedAndUntrackedFiles_When_SomeFilesAreIgnored()
    {
        using var directory = new TestDirectory();
        GitCommand.Run(directory.Path, "init", "--quiet");
        directory.Write(".gitignore", "obj/\n*.log\n");
        directory.Write("src/Tracked.cs", "class Tracked {}");
        GitCommand.Run(directory.Path, "add", ".gitignore", "src/Tracked.cs");
        directory.Write("src/Untracked.cs", "class Untracked {}");
        directory.Write("src/obj/Generated.cs", "class Generated {}");
        directory.Write("build.log", "log");

        var files = GitRepository.Discover(directory.Path)!.ListFiles(CancellationToken.None);

        Assert.Equal([".gitignore", "src/Tracked.cs", "src/Untracked.cs"], files.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ListFiles_Should_SkipNestedRepository_When_WorkTreeContainsOne()
    {
        using var directory = new TestDirectory();
        GitCommand.Run(directory.Path, "init", "--quiet");
        directory.Write("App.cs", "class App {}");
        var nested = directory.Combine("nested");
        Directory.CreateDirectory(nested);
        GitCommand.InitWithCommit(nested);

        var files = GitRepository.Discover(directory.Path)!.ListFiles(CancellationToken.None);

        Assert.Equal(["App.cs"], files);
    }

    [Fact]
    public void ListFiles_Should_ThrowGitException_When_WorkTreeDoesNotExist()
    {
        using var directory = new TestDirectory();
        var missing = directory.Combine("missing");
        var repository = new GitRepository(missing, Path.Combine(missing, ".git"), Path.Combine(missing, ".git"));

        Assert.Throws<GitException>(() => repository.ListFiles(CancellationToken.None));
    }

    private static bool HasGitAncestor(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (Path.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return true;
            }
        }

        return false;
    }
}
