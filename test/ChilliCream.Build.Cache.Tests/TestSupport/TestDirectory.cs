namespace ChilliCream.Build.Cache.TestSupport;

/// <summary>
/// A unique temporary directory, deleted on dispose.
/// </summary>
internal sealed class TestDirectory : IDisposable
{
    public TestDirectory()
    {
        // Resolve symlinks (macOS /var -> /private/var) so paths compare equal to what tools report.
        var root = new DirectoryInfo(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "chillicream-build-cache-tests"));
        root.Create();
        var resolvedRoot = root.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? root.FullName;
        Path = System.IO.Path.Combine(resolvedRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Path = new DirectoryInfo(Path).FullName;
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <summary>
    /// Writes a file (creating its directory) and returns its full path.
    /// </summary>
    public string Write(string relativePath, string content)
    {
        var path = Combine(relativePath.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp directory must not fail a test.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, as above.
        }
    }
}
