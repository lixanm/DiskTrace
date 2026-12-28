using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskTrace.Core;

internal static unsafe partial class Win
{
    // Both control codes accept a metadata-only handle. Never request disk
    // read or write access, and never equate an NTFS volume with its device.
    private const uint DiskExtents = 0x00560000;
    private const uint DiskGeometryEx = 0x000700A0;
    private const uint NtfsVolumeData = 0x00090064;

    [DllImport(Kernel, ExactSpelling = true, SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputSize,
        byte* output, int capacity, out int returned, nint overlapped);

    private static int Control(SafeFileHandle device, uint code, Span<byte> data)
    {
        if (device.IsInvalid) return 0;
        fixed (byte* output = data)
            return DeviceIoControl(device, code, 0, 0, output, data.Length, out int used, 0)
                && used >= 0 && used <= data.Length ? used : 0;
    }

    private static DiskLayout? ReadDiskLayout(string guid, long? volumeSize)
    {
        if (!guid.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        using var volume = CreateFileW(guid.TrimEnd('\\'), 0, 7, 0, 3, 0, 0);
        Span<byte> data = stackalloc byte[1024];
        int count = Control(volume, DiskExtents, data);
        if (!SingleExtent(data[..count], volumeSize, out uint disk, out long start, out long length))
            return null;
        using var physical = CreateFileW(@"\\.\PhysicalDrive" + disk, 0, 7, 0, 3, 0, 0);
        count = Control(physical, DiskGeometryEx, data);
        // DISK_GEOMETRY_EX.DiskSize follows the 24-byte DISK_GEOMETRY.
        long reported = count >= 32 ? BinaryPrimitives.ReadInt64LittleEndian(data[24..]) : 0;
        return new DiskLayout(disk, reported >= length && start <= reported - length ? reported : null, length);
    }

    // FSCTL_GET_NTFS_VOLUME_DATA, NTFS_VOLUME_DATA_BUFFER.MftValidDataLength.
    // It is the table's valid length, not its allocation or the MFT zone.
    internal static long? FileTableLength(string guid, uint serial)
    {
        if (!guid.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        using var volume = CreateFileW(guid.TrimEnd('\\'), 0, 7, 0, 3, 0, 0);
        Span<byte> data = stackalloc byte[96];
        if (Control(volume, NtfsVolumeData, data) < data.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != serial) return null;
        var length = BinaryPrimitives.ReadInt64LittleEndian(data[56..]);
        return length > 0 ? length : null;
    }

    internal static bool SingleExtent(ReadOnlySpan<byte> data, long? volumeSize, out uint disk,
        out long start, out long length)
    {
        disk = 0;
        start = length = 0;
        // One x64 DISK_EXTENT follows the aligned VOLUME_DISK_EXTENTS header.
        // A multi-extent volume must not inherit a made-up single disk size.
        if (data.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 1) return false;
        disk = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        start = BinaryPrimitives.ReadInt64LittleEndian(data[16..]);
        length = BinaryPrimitives.ReadInt64LittleEndian(data[24..]);
        return disk != uint.MaxValue && start >= 0 && length > 0 && length >= (volumeSize ?? 0);
    }
}
