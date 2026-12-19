namespace ChilliCream.Build.Cache.EndToEnd;

public class TestBuildTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Test_Should_ReuseCompilationAndRunTestsAgain_When_OutputsWereDeleted(bool useMtp, bool solution)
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
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """);
        var projectXml = $"""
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
                <WriteLinesToFile File="../$(MSBuildProjectName).compiled" Lines="compiled" />
              </Target>
            </Project>
            """;
        const string source = """
            using System;
            using Xunit;

            public class Probe
            {
                [Fact]
                public void Check() =>
                    Assert.Equal(Environment.GetEnvironmentVariable("EXPECTED_VALUE"), Lib.Value.Get().ToString());
            }
            """;
        workspace.Write("App/App.csproj", projectXml);
        workspace.Write("App/Program.cs", source);
        if (solution)
        {
            workspace.Write("Second/Second.csproj", projectXml);
            workspace.Write("Second/Program.cs", source);
            workspace.Write("Tests.slnx", """
                <Solution>
                  <Project Path="App/App.csproj" />
                  <Project Path="Second/Second.csproj" />
                  <Project Path="Lib/Lib.csproj" />
                </Solution>
                """);
        }

        workspace.SetEnvironment("EXPECTED_VALUE", "1");
        string[] project = useMtp ? ["--project", "App/App.csproj"] : ["App/App.csproj"];
        if (solution)
        {
            project = useMtp ? ["--solution", "Tests.slnx"] : ["Tests.slnx"];
        }

        BuildOutcome Test(params string[] args) => workspace.Dotnet(["test", .. project, .. args]);

        var first = solution ? Test("-v:n") : Test();
        Assert.True(first.ExitCode == 0, first.Output);
        if (solution)
        {
            Assert.Equal(3, workspace.EntryCount);
            workspace.WipeOutputs("Lib", "App", "Second");
            var restored = Test("-v:n");
            Assert.True(restored.ExitCode == 0, restored.Output);
            Assert.True(restored.Output.Contains("ChilliCream.Build.Cache: 3 hits", StringComparison.Ordinal), restored.Output);
            return;
        }

        Assert.Equal(2, workspace.EntryCount);
        var marker = workspace.GetPath("App.compiled");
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

        workspace.SetEnvironment("EXPECTED_VALUE", "1");
        Assert.Equal(0, workspace.RunTool("testbuild", "off", "--global").ExitCode);
        workspace.WipeOutputs();
        var disabled = Test();
        Assert.True(disabled.ExitCode == 0, disabled.Output);
        Assert.True(File.Exists(marker));
        File.Delete(marker);

        Assert.Equal(0, workspace.RunTool("testbuild", "on").ExitCode);
        workspace.WipeOutputs();
        var enabled = Test();
        Assert.True(enabled.ExitCode == 0, enabled.Output);
        Assert.False(File.Exists(marker));

        workspace.SetEnvironment("EXPECTED_VALUE", "2");
        workspace.SetLibValue("2");
        var changed = Test();
        Assert.True(changed.ExitCode == 0, changed.Output);
        Assert.True(File.Exists(marker));
    }
}
