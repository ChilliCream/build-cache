namespace ChilliCream.Build.Cache.Hashing;

/// <summary>
/// The size and last write time of a file, used to notice that a file changed.
/// </summary>
/// <param name="Size">The length in bytes, or -1 if the file does not exist.</param>
/// <param name="ModifiedTicks">The last write time in UTC ticks, or 0 if the file does not exist.</param>
internal readonly record struct FileStamp(long Size, long ModifiedTicks)
{
    public static FileStamp Missing { get; } = new(-1, 0);

    public static FileStamp Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks) : Missing;
    }
}
