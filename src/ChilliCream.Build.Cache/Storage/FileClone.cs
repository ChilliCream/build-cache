using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// Tries to create a private copy directly from a blob. The caller owns the unique staging
/// name and removes it on failure. Capability failures are remembered only for this build.
/// </summary>
internal sealed class FileClone
{
    private volatile bool _unavailable;

    public bool Available => !_unavailable;

    public bool TryCreate(string source, string staged)
    {
        if (_unavailable)
        {
            return false;
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (clonefile(source, staged, 0) == 0)
                {
                    return true;
                }

                _unavailable = Marshal.GetLastPInvokeError() is 18 or 45; // EXDEV, ENOTSUP
            }
            else if (OperatingSystem.IsLinux())
            {
                // FICLONE = _IOW(0x94, 9, int) on Linux architectures using asm-generic ioctl.
                using var input = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var output = File.OpenHandle(staged, FileMode.CreateNew, FileAccess.Write);
                if (ioctl(output, 0x40049409, input) == 0)
                {
                    return true;
                }

                _unavailable = Marshal.GetLastPInvokeError() is 18 or 25 or 95; // EXDEV, ENOTTY, EOPNOTSUPP
            }
            else if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                // Windows 11 24H2 / Server 2025 CopyFile can clone blocks on ReFS. Let the OS
                // decide whether this particular copy qualifies. Never claim a physical clone.
                var volume = VolumeOf(source);
                if (volume is not null && volume.Equals(VolumeOf(Path.GetDirectoryName(staged)!), StringComparison.OrdinalIgnoreCase)
                    && GetVolumeInformationW(volume, IntPtr.Zero, 0, out _, out _, out var flags, IntPtr.Zero, 0)
                    && (flags & 0x08000000) != 0) // FILE_SUPPORTS_BLOCK_REFCOUNTING
                {
                    File.Copy(source, staged);
                    return true;
                }

                _unavailable = true;
            }
            else
            {
                _unavailable = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Try the ordinary restore path, which can also use an existing local link source.
        }
        catch (EntryPointNotFoundException)
        {
            _unavailable = true;
        }

        return false;
    }

    private static string? VolumeOf(string path)
    {
        var buffer = new char[Math.Max(261, path.Length + 2)];
        return GetVolumePathNameW(path, buffer, buffer.Length) ? new string(buffer, 0, Array.IndexOf(buffer, '\0')) : null;
    }

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int ioctl(SafeFileHandle destination, nuint request, SafeFileHandle source);

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int clonefile(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination,
        uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetVolumePathNameW(string path, [Out] char[] volume, int length);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetVolumeInformationW(
        string root, IntPtr label, int labelLength, out uint serial, out uint maxComponentLength,
        out uint flags, IntPtr fileSystemName, int nameLength);
}
