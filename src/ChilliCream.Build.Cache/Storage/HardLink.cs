using System.Runtime.InteropServices;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// Creates hard links: a second directory entry for the content of an existing file.
/// </summary>
internal static class HardLink
{
    private const int UnixCrossDevice = 18;
    private const int WindowsNotSameDevice = 17;

    /// <summary>
    /// Makes <paramref name="newLink"/> a hard link to <paramref name="existingFile"/>.
    /// <paramref name="newLink"/> must not exist.
    /// </summary>
    public static HardLinkResult TryCreate(string existingFile, string newLink)
    {
        if (OperatingSystem.IsWindows())
        {
            if (CreateHardLinkW(newLink, existingFile, IntPtr.Zero))
            {
                return HardLinkResult.Created;
            }

            return Marshal.GetLastPInvokeError() == WindowsNotSameDevice ? HardLinkResult.OtherFileSystem : HardLinkResult.Failed;
        }

        if (link(existingFile, newLink) == 0)
        {
            return HardLinkResult.Created;
        }

        return Marshal.GetLastPInvokeError() == UnixCrossDevice ? HardLinkResult.OtherFileSystem : HardLinkResult.Failed;
    }

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int link(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);
}

/// <summary>
/// The outcome of <see cref="HardLink.TryCreate"/>.
/// </summary>
internal enum HardLinkResult
{
    /// <summary>The link exists now.</summary>
    Created,

    /// <summary>The two paths are on different file systems, so no file there can be linked.</summary>
    OtherFileSystem,

    /// <summary>The link could not be created for another reason (link limit, permissions).</summary>
    Failed
}
