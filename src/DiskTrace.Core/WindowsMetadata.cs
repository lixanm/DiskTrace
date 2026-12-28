using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DiskTrace.Core;

// Only directory listing and file attribute access. Opening a single component
// relative to a pinned directory avoids re-parsing a mutable parent path.
internal static unsafe partial class Win
{
    private const string Kernel = "kernel32.dll";
    private const uint Attributes = 0x80, ListDirectory = 1, Synchronize = 0x100000;
    private const uint NoRecall = 0x400000, OpenReparsePoint = 0x200000;
    internal const uint DirectoryFlag = 0x10, Sparse = 0x200, Compressed = 0x800;
    private const uint ReparsePoint = 0x400, RemoteData = 0x1000 | 0x40000 | 0x400000;

    internal static string? Exclusion(uint attributes) => (attributes & RemoteData) != 0
        ? "离线或云端占位项，已跳过" : (attributes & ReparsePoint) != 0 ? "重解析点或目录链接，已跳过" : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct DiskSpace
    {
        public ulong Total, Available, PoolUnavailable, CallerTotal, CallerAvailable, CallerUnavailable;
        public ulong Used, Reserved, StorageReserve, Committed, PoolAvailable;
        public uint SectorsPerUnit, BytesPerSector;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Identity { public ulong Volume; public FileKey Key; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Basic { public long Created, Accessed, Written, Changed; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Standard { public long Allocation, Length; public uint Links; public byte Pending, Directory; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Compression { public long Size; public ushort Format; public byte Unit, Chunk, Cluster, Reserved1, Reserved2, Reserved3; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct DirectoryEntry
    {
        public uint Next, Index;
        public long Created, Accessed, Written, Changed, Length, Allocation;
        public uint Flags, NameBytes, EaSize, Tag;
        public FileKey Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeName { public ushort Length, Capacity; public char* Pointer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public nint Root;
        public UnicodeName* Name;
        public uint Flags;
        public nint SecurityDescriptor, SecurityQuality;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public nint Status, Info; }

    [DllImport(Kernel, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder guid, int capacity);
    [DllImport(Kernel, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, StringBuilder name, int cch, out uint serial, out uint component,
        out uint flags, StringBuilder fs, int fsCch);
    [DllImport(Kernel, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetDiskSpaceInformationW(string root, out DiskSpace data);
    [DllImport(Kernel, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint attributes,
        uint disposition, uint flags, nint template);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, void* buffer, int length);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtOpenFile(out SafeFileHandle handle, uint desiredAccess, ref ObjectAttributes attributes,
        out IoStatus io, uint share, uint options);
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    internal static Volume ReadVolume(string root)
    {
        Volume Bad(string reason) => new(root, "", "", "", 0, default, reason);
        try
        {
            if (new DriveInfo(root).DriveType != DriveType.Fixed) return Bad("只支持本机固定 NTFS 卷");
            var label = new StringBuilder(261);
            var fs = new StringBuilder(64);
            var guid = new StringBuilder(128);
            if (!GetVolumeInformationW(root, label, label.Capacity, out uint serial, out _, out _, fs, fs.Capacity))
                return Bad("磁盘未就绪或无法读取卷信息");
            if (!GetVolumeNameForVolumeMountPointW(root, guid, guid.Capacity))
                return Bad("无法验证卷身份，已禁用扫描");
            string guidPath = guid.ToString();
            var space = SpaceOf(guidPath);
            return new(root, label.ToString(), fs.ToString(), guidPath, serial, space,
                fs.ToString() == "NTFS" ? null : $"暂不支持 {fs}，请选择 NTFS 固定卷",
                ReadDiskLayout(guidPath, space.Total));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { return Bad("无法访问此卷"); }
    }

    private static Space SpaceOf(string root)
    {
        try
        {
            if (GetDiskSpaceInformationW(root, out var d) != 0) return default;
            ulong cluster = (ulong)d.BytesPerSector * d.SectorsPerUnit;
            return MeasureSpace(d.Total, d.Available, d.Used, d.Reserved, d.PoolUnavailable, cluster);
        }
        catch (Exception e) when (e is EntryPointNotFoundException or OverflowException) { return default; }
    }

    internal static Space MeasureSpace(ulong total, ulong free, ulong used, ulong reserved,
        ulong poolUnavailable, ulong cluster)
    {
        if (total == 0 || cluster == 0 || total > long.MaxValue / cluster || free > total) return default;
        var space = new Space((long)(total * cluster), (long)(free * cluster));
        if (poolUnavailable != 0 || used > total - free || total - free - used != reserved)
            return space;
        return space with { Reserved = (long)(reserved * cluster) };
    }

    internal static SafeFileHandle Root(string root, bool list = true)
    {
        string path = root.StartsWith(@"\\?\", StringComparison.Ordinal) ? root : @"\\?\" + Path.GetFullPath(root);
        var handle = CreateFileW(path, Attributes | (list ? ListDirectory : 0), 7, 0, 3,
            0x2000000 | OpenReparsePoint | 0x100000, 0);
        if (!handle.IsInvalid) return handle;
        int code = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(code);
    }

    internal static bool ValidName(ReadOnlySpan<char> name) => name.Length is > 0 and <= 32767
        && !name.SequenceEqual(".") && !name.SequenceEqual("..") && name.IndexOfAny("\\/:\0") < 0;

    internal static SafeFileHandle Child(SafeFileHandle parent, ReadOnlySpan<char> name, bool directory, bool list = true)
    {
        if (!ValidName(name)) throw new Win32Exception(123);
        fixed (char* p = name)
        {
            var len = (ushort)(name.Length * 2);
            var unicode = new UnicodeName { Length = len, Capacity = len, Pointer = p };
            var oa = new ObjectAttributes { Length = sizeof(ObjectAttributes), Root = parent.DangerousGetHandle(), Name = &unicode };
            uint options = OpenReparsePoint | 0x20u | (directory ? 1u : NoRecall | 0x40u);
            int status = NtOpenFile(out var file, Attributes | Synchronize | (directory && list ? ListDirectory : 0), ref oa, out _, 7, options);
            GC.KeepAlive(parent);
            if (status == 0) return file;
            file?.Dispose();
            throw new Win32Exception((int)RtlNtStatusToDosError(status));
        }
    }

    private static T Query<T>(SafeFileHandle h, int code) where T : unmanaged
    {
        T data;
        if (!GetFileInformationByHandleEx(h, code, &data, sizeof(T))) throw new Win32Exception(Marshal.GetLastWin32Error());
        return data;
    }

    internal static Identity Id(SafeFileHandle h) => Query<Identity>(h, 18);
    internal static Basic AttributesOf(SafeFileHandle h) => Query<Basic>(h, 0);
    internal static Standard SizeOf(SafeFileHandle h) => Query<Standard>(h, 1);
    internal static long StorageOf(SafeFileHandle h) => Query<Compression>(h, 8).Size;

    internal static bool Next(SafeFileHandle h, byte* buffer, int size)
    {
        if (GetFileInformationByHandleEx(h, 19, buffer, size)) return true;
        int error = Marshal.GetLastWin32Error();
        if (error is 18 or 38) return false;
        throw new Win32Exception(error);
    }

    internal static FileRow ReadFile(SafeFileHandle handle, ulong serial, FileKey expected, long creation)
    {
        var id = Id(handle);
        var basic = AttributesOf(handle);
        if (id.Volume != serial || id.Key == default || id.Key != expected || basic.Created != creation ||
            Exclusion(basic.Flags) != null || (basic.Flags & DirectoryFlag) != 0) throw new Win32Exception(1006);
        var meta = SizeOf(handle);
        if (meta.Pending != 0 || meta.Directory != 0 || meta.Links == 0 || meta.Length < 0) throw new Win32Exception(303);
        long allocated = meta.Allocation;
        if ((basic.Flags & (Sparse | Compressed)) != 0)
        {
            try { allocated = StorageOf(handle); }
            catch (Win32Exception) { allocated = -1; }
        }
        return new FileRow { Key = id.Key, Created = basic.Created, Written = basic.Written, Logical = meta.Length,
            Size = allocated >= 0 ? allocated : -1, Attributes = basic.Flags, Links = meta.Links };
    }

    internal static string Reason(int code) => code switch
    {
        2 or 3 or 303 => "扫描期间已消失或正被移除",
        5 => "没有读取权限",
        32 or 33 => "对象繁忙，暂时无法读取",
        1006 => "扫描期间对象或属性已变化",
        206 => "路径过长",
        _ => "元数据读取失败"
    };
}
