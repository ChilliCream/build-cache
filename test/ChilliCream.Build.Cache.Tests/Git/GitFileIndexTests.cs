namespace ChilliCream.Build.Cache.Git;

public class GitFileIndexTests
{
    private static readonly string s_root = Path.Combine(Path.GetTempPath(), "repo");

    [Fact]
    public void GetFilesUnder_Should_ReturnFilesAtAnyDepth_When_DirectoryHasNestedFiles()
    {
        var index = new GitFileIndex(s_root, ["src/Lib/A.cs", "src/Lib/Sub/B.cs", "src/App/C.cs", "README.md"]);

        var files = index.GetFilesUnder(Path.Combine(s_root, "src", "Lib"));

        Assert.Equal(
            [Path.Combine(s_root, "src", "Lib", "A.cs"), Path.Combine(s_root, "src", "Lib", "Sub", "B.cs")],
            files);
    }

    [Fact]
    public void GetFilesUnder_Should_ExcludeSiblingDirectory_When_ItSharesThePrefix()
    {
        var index = new GitFileIndex(s_root, ["src/Lib/A.cs", "src/Lib.Tests/T.cs", "src/LibOther/O.cs"]);

        var files = index.GetFilesUnder(Path.Combine(s_root, "src", "Lib"));

        Assert.Equal([Path.Combine(s_root, "src", "Lib", "A.cs")], files);
    }

    [Fact]
    public void GetFilesUnder_Should_ReturnAllFiles_When_DirectoryIsTheRoot()
    {
        var index = new GitFileIndex(s_root, ["b.txt", "a/c.txt"]);

        Assert.Equal(2, index.GetFilesUnder(s_root).Count);
    }

    [Fact]
    public void GetFilesUnder_Should_ReturnNothing_When_DirectoryIsOutsideWorkTree()
    {
        var index = new GitFileIndex(s_root, ["src/Lib/A.cs"]);

        Assert.Empty(index.GetFilesUnder(Path.Combine(Path.GetTempPath(), "other")));
    }

    [Fact]
    public void ToRelative_Should_UseForwardSlashes_When_PathIsInsideWorkTree()
    {
        var index = new GitFileIndex(s_root, []);

        Assert.Equal("src/Lib/A.cs", index.ToRelative(Path.Combine(s_root, "src", "Lib", "A.cs")));
        Assert.Equal(string.Empty, index.ToRelative(s_root));
    }

    [Fact]
    public void ToRelative_Should_ReturnNull_When_PathOnlySharesThePrefix()
    {
        var index = new GitFileIndex(s_root, []);

        Assert.Null(index.ToRelative(s_root + "-sibling"));
        Assert.Null(index.ToRelative(Path.GetTempPath()));
    }
}
