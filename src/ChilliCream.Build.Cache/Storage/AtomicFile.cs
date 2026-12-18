namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// Writes files so readers see either the old or the complete new content, never a partial file.
/// </summary>
internal static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="path"/>, replacing any existing file.
    /// </summary>
    public static void WriteAllText(string path, string content, string tempDirectory)
    {
        var temp = CreateTempPath(tempDirectory, path);
        File.WriteAllText(temp, content);
        MoveReplacing(temp, path);
    }

    /// <summary>
    /// Moves a staged file into place, replacing any existing file.
    /// </summary>
    public static void MoveReplacing(string stagedPath, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Move(stagedPath, path, overwrite: true);
    }

    /// <summary>
    /// Moves a staged file into place unless a file already exists there. Returns
    /// <see langword="false"/> and deletes the staged file when another writer got there first;
    /// for content-addressed files both contents are identical.
    /// </summary>
    /// <remarks>
    /// On Unix, .NET checks for the target and then renames, so two writers racing for the same
    /// path can both succeed, the second replacing the first atomically. Only use this for
    /// content-addressed files, where the replacement has the same content.
    /// </remarks>
    public static bool MoveIfAbsent(string stagedPath, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.Move(stagedPath, path, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(stagedPath);
            return false;
        }
    }

    /// <summary>
    /// Returns a unique path in <paramref name="tempDirectory"/> for staging <paramref name="path"/>.
    /// The temp directory must be on the same volume as the target for the move to be atomic.
    /// </summary>
    public static string CreateTempPath(string tempDirectory, string path)
    {
        Directory.CreateDirectory(tempDirectory);
        return Path.Combine(tempDirectory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
    }
}
