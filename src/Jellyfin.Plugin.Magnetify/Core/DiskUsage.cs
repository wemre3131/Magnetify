using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// Measures how much disk space a cache directory really uses. Torrent files are
/// created sparse, so <see cref="FileInfo.Length"/> reports the full size even when
/// only a few pieces have been downloaded. Linux and macOS are measured with
/// <c>SEEK_DATA</c>/<c>SEEK_HOLE</c>; Windows uses the allocated size returned by
/// <c>GetCompressedFileSize</c>.
/// </summary>
public static class DiskUsage
{
    private const int SeekSet = 0;
    private const int LinuxSeekData = 3;
    private const int LinuxSeekHole = 4;
    private const int MacSeekHole = 3;
    private const int MacSeekData = 4;
    private const int NoSuchAddress = 6; // ENXIO

    /// <summary>
    /// Gets the allocated size of a file or directory tree.
    /// </summary>
    /// <param name="path">The file or directory.</param>
    /// <returns>The allocated size in bytes.</returns>
    public static long GetPathBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0;
        }

        try
        {
            if (File.Exists(path))
            {
                return GetFileBytes(path);
            }

            if (!Directory.Exists(path))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += GetFileBytes(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file may disappear while the cache is being measured.
                }
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Gets the allocated size of a single file.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <returns>The allocated size in bytes.</returns>
    public static long GetFileBytes(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return GetWindowsAllocatedBytes(path);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var bytes = GetUnixAllocatedBytes(path);
            if (bytes >= 0)
            {
                return bytes;
            }
        }

        return new FileInfo(path).Length;
    }

    private static long GetUnixAllocatedBytes(string path)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            var length = stream.Length;
            if (length == 0)
            {
                return 0;
            }

            var fd = stream.SafeFileHandle.DangerousGetHandle().ToInt32();
            var seekData = OperatingSystem.IsMacOS() ? MacSeekData : LinuxSeekData;
            var seekHole = OperatingSystem.IsMacOS() ? MacSeekHole : LinuxSeekHole;

            long total = 0;
            long position = 0;
            while (position < length)
            {
                var data = NativeMethods.LSeek(fd, position, seekData);
                if (data < 0)
                {
                    // ENXIO means there is no more data in the file.
                    return Marshal.GetLastPInvokeError() == NoSuchAddress ? total : -1;
                }

                var hole = NativeMethods.LSeek(fd, data, seekHole);
                if (hole < 0)
                {
                    hole = length;
                }

                hole = Math.Min(hole, length);
                if (hole <= data)
                {
                    return total;
                }

                total += hole - data;
                position = hole;
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return -1;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static long GetWindowsAllocatedBytes(string path)
    {
        try
        {
            var low = NativeMethods.GetCompressedFileSize(path, out var high);
            if (low == uint.MaxValue && Marshal.GetLastPInvokeError() != 0)
            {
                return new FileInfo(path).Length;
            }

            return ((long)high << 32) | low;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static class NativeMethods
    {
        [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
        internal static extern long LSeek(int fileDescriptor, long offset, int whence);

        [DllImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint GetCompressedFileSize(string fileName, out uint fileSizeHigh);
    }
}
