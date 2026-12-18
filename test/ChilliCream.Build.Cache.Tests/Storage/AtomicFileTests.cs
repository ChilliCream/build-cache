using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Storage;

public class AtomicFileTests
{
    [Fact]
    public void WriteAllText_Should_ReplaceContent_When_FileExists()
    {
        using var directory = new TestDirectory();
        var target = directory.Write("data/file.txt", "old");

        AtomicFile.WriteAllText(target, "new", directory.Combine("tmp"));

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(directory.Combine("tmp")));
    }

    [Fact]
    public void MoveIfAbsent_Should_KeepExistingFile_When_TargetAlreadyExists()
    {
        using var directory = new TestDirectory();
        var target = directory.Write("blob", "first");
        var staged = directory.Write("staged", "second");

        var moved = AtomicFile.MoveIfAbsent(staged, target);

        Assert.False(moved);
        Assert.Equal("first", File.ReadAllText(target));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void MoveIfAbsent_Should_MoveFileAndCreateDirectory_When_TargetIsAbsent()
    {
        using var directory = new TestDirectory();
        var staged = directory.Write("staged", "content");
        var target = directory.Combine("a", "b", "blob");

        var moved = AtomicFile.MoveIfAbsent(staged, target);

        Assert.True(moved);
        Assert.Equal("content", File.ReadAllText(target));
    }
}
