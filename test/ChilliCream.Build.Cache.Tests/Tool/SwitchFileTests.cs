using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Tool;

public class SwitchFileTests
{
    [Fact]
    public void Set_Should_ReplaceSwitchAndKeepOtherLines_When_FileExists()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("config", "cache = on\nhardlinks=off\n");

        SwitchFile.Set(file, SwitchFile.Cache, on: false);

        Assert.Equal(["hardlinks=off", "cache=off"], File.ReadAllLines(file));
    }

    [Fact]
    public void Set_Should_CreateFileAndFolder_When_TheyAreMissing()
    {
        using var directory = new TestDirectory();
        var file = directory.Combine("chillicream-build-cache", "config");

        SwitchFile.Set(file, SwitchFile.HardLinks, on: true);

        Assert.Equal(["hardlinks=on"], File.ReadAllLines(file));
    }

    [Fact]
    public void Get_Should_ReturnNull_When_SwitchIsNotSet()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("config", "hardlinks=on\n");

        Assert.Null(SwitchFile.Get(file, SwitchFile.Cache));
        Assert.True(SwitchFile.Get(file, SwitchFile.HardLinks));
        Assert.Null(SwitchFile.Get(directory.Combine("missing"), SwitchFile.Cache));
    }
}
