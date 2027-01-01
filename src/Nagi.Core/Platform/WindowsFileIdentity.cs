using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Nagi.Core.Platform;

[SupportedOSPlatform("windows")]
internal static partial class WindowsFileIdentity
{
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileIdInfo = 18;

    public static unsafe string? Read(string path)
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
}
