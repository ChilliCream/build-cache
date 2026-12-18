namespace ChilliCream.Build.Cache.Requests;

public class RequestClassifierTests
{
    private static readonly string[] s_defaultBuild = ["Build"];

    [Fact]
    public void Classify_Should_ReturnCacheable_When_OnlyBuildIsRequested()
    {
        var result = RequestClassifier.Classify(["Build"], s_defaultBuild, hasGraphNode: true, isOuterBuild: false);

        Assert.Equal(["Build"], Assert.IsType<RequestClassification.Cacheable>(result).Targets);
    }

    [Fact]
    public void Classify_Should_ReturnSortedTargets_When_ReferenceRequestsInformationTargets()
    {
        // The target list a referencing project requests in a graph build, in MSBuild's order.
        var result = RequestClassifier.Classify(
            [
                "GetTargetFrameworks",
                "Build",
                "GetNativeManifest",
                "GetCopyToOutputDirectoryItems",
                "GetTargetFrameworksWithPlatformForSingleTargetFramework"
            ],
            s_defaultBuild,
            hasGraphNode: true,
            isOuterBuild: false);

        Assert.Equal(
            [
                "Build",
                "GetCopyToOutputDirectoryItems",
                "GetNativeManifest",
                "GetTargetFrameworks",
                "GetTargetFrameworksWithPlatformForSingleTargetFramework"
            ],
            Assert.IsType<RequestClassification.Cacheable>(result).Targets);
    }

    [Fact]
    public void Classify_Should_ReturnSameTargets_When_SolutionAndProjectBuildsOrderThemDifferently()
    {
        var fromSolution = RequestClassifier.Classify(
            ["Build", "GetTargetFrameworks", "GetNativeManifest"], s_defaultBuild, true, false);
        var fromProject = RequestClassifier.Classify(
            ["GetTargetFrameworks", "build", "GetNativeManifest"], s_defaultBuild, true, false);

        Assert.Equal(
            Assert.IsType<RequestClassification.Cacheable>(fromSolution).Targets,
            Assert.IsType<RequestClassification.Cacheable>(fromProject).Targets,
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_Should_UseDefaultTargets_When_NoTargetIsRequested()
    {
        var result = RequestClassifier.Classify([], s_defaultBuild, hasGraphNode: true, isOuterBuild: false);

        Assert.Equal(["Build"], Assert.IsType<RequestClassification.Cacheable>(result).Targets);
    }

    [Theory]
    [InlineData("VSTest")]
    [InlineData("Pack")]
    [InlineData("Publish")]
    [InlineData("Clean")]
    [InlineData("Restore")]
    [InlineData("ComputeRunArguments")]
    [InlineData("InitializeSourceRootMappedPaths")]
    public void Classify_Should_ReturnNotCacheable_When_TargetHasSideEffectsOrIsUnknown(string target)
    {
        var result = RequestClassifier.Classify([target], s_defaultBuild, hasGraphNode: true, isOuterBuild: false);

        Assert.Contains(target, Assert.IsType<RequestClassification.NotCacheable>(result).Reason);
    }

    [Fact]
    public void Classify_Should_ReturnNotCacheable_When_BuildIsCombinedWithOtherTarget()
    {
        var result = RequestClassifier.Classify(["Build", "Pack"], s_defaultBuild, hasGraphNode: true, isOuterBuild: false);

        Assert.Contains("Pack", Assert.IsType<RequestClassification.NotCacheable>(result).Reason);
    }

    [Fact]
    public void Classify_Should_ReturnNotCacheable_When_OnlyInformationTargetsAreRequested()
    {
        var result = RequestClassifier.Classify(["GetTargetFrameworks"], s_defaultBuild, hasGraphNode: true, isOuterBuild: false);

        Assert.Contains("Build target", Assert.IsType<RequestClassification.NotCacheable>(result).Reason);
    }

    [Fact]
    public void Classify_Should_ReturnNotCacheable_When_RequestHasNoGraphNode()
    {
        var result = RequestClassifier.Classify(["Build"], s_defaultBuild, hasGraphNode: false, isOuterBuild: false);

        Assert.Contains("graph", Assert.IsType<RequestClassification.NotCacheable>(result).Reason);
    }

    [Fact]
    public void Classify_Should_ReturnNotCacheable_When_NodeIsOuterBuild()
    {
        var result = RequestClassifier.Classify(["Build"], s_defaultBuild, hasGraphNode: true, isOuterBuild: true);

        Assert.Contains("outer build", Assert.IsType<RequestClassification.NotCacheable>(result).Reason);
    }
}
