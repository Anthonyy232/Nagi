using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Nagi.Core.Platform;

[SupportedOSPlatform("windows")]
internal static partial class WindowsFileSystem
{
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileIdInfo = 18;

    public static unsafe string? GetLocalFileId(string path)
    {
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, OpenReparsePoint, 0);
        FileInformation info;
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, &info) ||
            info.Links != 1 || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
            !GetFileInformationByHandleEx(handle, FileIdInfo, out var id, (uint)sizeof(FileIdentity)) ||
            id.File == Guid.Empty) return null;

        // File IDs can be reused after deletion.
        return $"{id.Volume:X16}{id.File:N}{info.Created:X16}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        public ulong Volume;
        public Guid File;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint VolumeSerial;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandle(SafeFileHandle file, FileInformation* info);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileIdentity id, uint size);

    private const int UniversalNameInfoLevel = 1;
    private const int ErrorMoreData = 234;

    [LibraryImport("mpr.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WNetGetUniversalNameW(string path, int level, nint buffer, ref int size);

    public static string ResolveMappedDriveToUnc(string path)
    {
        if (path.Length < 2 || path[1] != ':') return path;
        try
        {
            if (new DriveInfo(path[..2]).DriveType != DriveType.Network) return path;
        }
        catch (ArgumentException) { return path; }

        var size = 0;
        if (WNetGetUniversalNameW(path, UniversalNameInfoLevel, 0, ref size) != ErrorMoreData ||
            size < IntPtr.Size) return path;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (WNetGetUniversalNameW(path, UniversalNameInfoLevel, buffer, ref size) != 0) return path;
            var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer));
            return string.IsNullOrEmpty(name) ? path : name;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
