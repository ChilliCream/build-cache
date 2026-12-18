using ChilliCream.Build.Cache.Storage;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using TaskItem = Microsoft.Build.Utilities.TaskItem;

namespace ChilliCream.Build.Cache.Results;

public class TargetResultSerializerTests
{
    [Fact]
    public void ToStoredItem_Should_KeepEscapedForm_When_ItemHasSpecialCharacters()
    {
        var item = new TaskItem("bin/Lib%3Bx.dll");
        ((ITaskItem2)item).SetMetadataValueLiteral("Aliases", "a;b");

        var stored = TargetResultSerializer.ToStoredItem(item);

        Assert.Equal("bin/Lib%3Bx.dll", stored.Spec);
        Assert.Equal("a%3bb", stored.Metadata["Aliases"], ignoreCase: true);
    }

    [Fact]
    public void ToPluginResults_Should_RestoreItemsAndMetadata_When_RoundTripped()
    {
        var item = new TaskItem("bin/Lib%3Bx.dll");
        ((ITaskItem2)item).SetMetadataValueLiteral("Aliases", "a;b");
        item.SetMetadata("ReferenceOutputAssembly", "true");
        StoredTargetResult[] stored = [new("GetTargetPath", true, [TargetResultSerializer.ToStoredItem(item)])];

        var result = Assert.Single(TargetResultSerializer.ToPluginResults(stored));

        Assert.Equal("GetTargetPath", result.TargetName);
        Assert.Equal(BuildResultCode.Success, result.ResultCode);
        var restored = Assert.Single(result.TaskItems);
        Assert.Equal("bin/Lib;x.dll", restored.ItemSpec);
        Assert.Equal("a;b", restored.GetMetadata("Aliases"));
        Assert.Equal("true", restored.GetMetadata("ReferenceOutputAssembly"));
    }

    [Fact]
    public void ToPluginResults_Should_ReportFailure_When_StoredResultFailed()
    {
        StoredTargetResult[] stored = [new("Build", false, [])];

        var result = Assert.Single(TargetResultSerializer.ToPluginResults(stored));

        Assert.Equal(BuildResultCode.Failure, result.ResultCode);
    }
}
