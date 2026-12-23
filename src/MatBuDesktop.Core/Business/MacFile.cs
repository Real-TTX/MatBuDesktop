using System.Runtime.InteropServices;

namespace MatBuDesktop.Core.Business;

/// <summary>The one thing .NET does not tell about a file on a Mac.</summary>
internal static partial class MacFile
{
    // struct stat of macOS (64-bit inodes): st_flags lies behind st_blksize.
    private const int StatSize = 144, FlagsOffset = 116;
    private const uint Dataless = 0x40000000;

    [LibraryImport("libc", EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetStatus(string path, Span<byte> status);

    /// <summary>iCloud Drive and other file providers: the name is here, the content is not.</summary>
    public static bool IsInCloud(string path)
    {
        Span<byte> status = stackalloc byte[StatSize];
        return GetStatus(path, status) == 0 && (MemoryMarshal.Read<uint>(status[FlagsOffset..]) & Dataless) != 0;
    }
}
