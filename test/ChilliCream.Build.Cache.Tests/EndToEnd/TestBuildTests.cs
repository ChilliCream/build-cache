namespace ChilliCream.Build.Cache.EndToEnd;

public class TestBuildTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Test_Should_ReuseCompilationAndRunTestsAgain_When_OutputsWereDeleted(bool useMtp)
    {
        using var workspace = BuildWorkspace.Create();
        if (useMtp)
        {
            workspace.Write("global.json", """{"test":{"runner":"Microsoft.Testing.Platform"}}""");
        }

        var runner = useMtp
            ? """<PackageReference Include="xunit.v3.mtp-v2" Version="3.2.2" />"""
            : """
              <PackageReference Include="xunit.v3" Version="3.1.0" />
              <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
              <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
              """;
        workspace.Write("Directory.Build.props", """
            <Project>
              <PropertyGroup>
                <ChilliCreamBuildCacheTestBuild>true</ChilliCreamBuildCacheTestBuild>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """);
        workspace.Write("App/App.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <OutputType>Exe</OutputType>
                <UseMicrosoftTestingPlatformRunner>{useMtp}</UseMicrosoftTestingPlatformRunner>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Lib/Lib.csproj" />
                {runner}
              </ItemGroup>
              <Target Name="RecordCompilation" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="../compiled.txt" Lines="compiled" />
              </Target>
            </Project>
            """);
        workspace.Write("App/Program.cs", """
            using System;
            using Xunit;

            public class Probe
            {
                [Fact]
                public void Check() =>
                    Assert.Equal(Environment.GetEnvironmentVariable("EXPECTED_VALUE"), Lib.Value.Get().ToString());
            }
            """);

        workspace.SetEnvironment("EXPECTED_VALUE", "1");
        string[] project = useMtp ? ["--project", "App/App.csproj"] : ["App/App.csproj"];
        BuildOutcome Test(params string[] args) => workspace.Dotnet(["test", .. project, .. args]);

        var first = Test();
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(2, workspace.EntryCount);
        var marker = workspace.GetPath("compiled.txt");
        Assert.True(File.Exists(marker));
        File.Delete(marker);
        workspace.WipeOutputs();

        var skipped = Test("--no-build");
        Assert.NotEqual(0, skipped.ExitCode);
        Assert.False(File.Exists(workspace.GetPath("App/bin/Debug/net10.0/App.dll")));
        Assert.False(File.Exists(marker));

        workspace.SetEnvironment("EXPECTED_VALUE", "2");
        var failed = Test();
        Assert.NotEqual(0, failed.ExitCode);
        Assert.Contains("Probe.Check", failed.Output);
        Assert.False(File.Exists(marker));

        workspace.SetLibValue("2");
        var changed = Test();
        Assert.True(changed.ExitCode == 0, changed.Output);
        Assert.True(File.Exists(marker));
    }
}
