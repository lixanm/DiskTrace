using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DiskTrace.Core;

public static class Volumes
{
    public static string SystemRoot => Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
    public static List<Volume> GetAll() => Environment.GetLogicalDrives()
        .Select(Win.ReadVolume).OrderByDescending(x => x.Root == SystemRoot).ThenBy(x => x.Root).ToList();

    public static Volume Verify(Volume expected)
    {
        var current = Win.ReadVolume(expected.Root);
        if (!current.Supported || current.Key != expected.Key)
            throw new ScanException("磁盘已离线或卷身份发生变化，请刷新磁盘列表。");
        return current;
    }
}

public sealed class VolumeScanner
{
    private sealed class Frame(int folder, SafeFileHandle handle)
    {
        public readonly int Folder = folder;
        public readonly SafeFileHandle Handle = handle;
        public int Child;
    }

    private readonly HashSet<FileKey> _visited = [];
    private readonly Stack<Frame> _frames = [];
    private readonly Stopwatch _throttle = new();
    private readonly CancellationToken _ct;
    private readonly Action<ScanProgress>? _progress;
    private readonly string _storage;
    private readonly ParallelOptions _readers;
    private readonly int[] _offsets = new int[768];
    private readonly (FileRow Row, int Error)[] _results = new (FileRow, int)[768];
    private FileKey _storageKey;
    private bool _excludedStorage;
    private readonly BlockedListings _blocked = new();
    private Snapshot _snapshot = null!;
    private ulong _serial;
    private int _processed;
    private string _root = "";

    public VolumeScanner(string storage, Action<ScanProgress>? progress = null, CancellationToken cancellation = default)
    {
        _storage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storage));
        _progress = progress;
        _ct = cancellation;
        _readers = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
    }

    public Snapshot Scan(Volume selected, string trigger = "手动") => ScanCore(selected, selected.Root, trigger);

    // Only the assembly's integration tests may substitute an isolated directory.
    internal Snapshot ScanCore(Volume selected, string root, string trigger)
    {
        _ct.ThrowIfCancellationRequested();
        _root = root;
        var start = DateTimeOffset.UtcNow;
        _progress?.Invoke(new(0, 0, root, "正在核对磁盘"));
        var volume = Volumes.Verify(selected);
        _snapshot = new Snapshot(new ScanInfo { Volume = volume, Start = start, Trigger = trigger });
        _visited.Clear();
        _processed = 0;
        _storageKey = default;
        _excludedStorage = false;
        _blocked.Reset();
        _throttle.Restart();

        try
        {
            using var h = Win.Root(root);
            var identity = Win.Id(h);
            var basic = Win.AttributesOf(h);
            if (identity.Key == default || Win.Exclusion(basic.Flags) != null ||
                (basic.Flags & Win.DirectoryFlag) == 0 || unchecked((uint)identity.Volume) != volume.Serial)
                throw new ScanException("无法确认根目录和卷的身份，本次未保存。");
            _serial = identity.Volume;
            _snapshot.Root.Key = identity.Key;
            _snapshot.Root.Created = basic.Created;
            _snapshot.Root.Written = basic.Written;
            _visited.Add(identity.Key);
            if (Directory.Exists(_storage))
            {
                using var own = Win.Root(_storage, false);
                var ownId = Win.Id(own);
                if (ownId.Volume == _serial) _storageKey = ownId.Key;
            }

            Walk(h);
            _ct.ThrowIfCancellationRequested();
            Report(0, "正在去重并汇总", true);
            _snapshot.Seal(_ct, Retry);
            _ct.ThrowIfCancellationRequested();
            // Publication happens after the free-space sample. The archive
            // at time B includes A's file and can reflect older rotations.
            var blocked = _blocked.Finish(_snapshot, _ct);
            var tableLength = Win.FileTableLength(volume.GuidPath, volume.Serial);
            long? archives = _excludedStorage
                ? HistoryStore.ArchiveBytes(_storage, _storageKey, _serial, _ct) : null;
            var endVolume = Volumes.Verify(volume);
            var sample = DateTimeOffset.UtcNow;
            if (endVolume.Space.Total != volume.Space.Total) endVolume = endVolume with { Space = default };
            if (Win.Id(h).Key != identity.Key) throw new ScanException("根目录已变化，本次未保存。");
            long? startFree = volume.Space.Valid && endVolume.Space.Valid ? volume.Space.Free : null;
            _snapshot.Info = _snapshot.Info with
            {
                Volume = endVolume, Sample = sample, End = DateTimeOffset.UtcNow,
                Observations = new(startFree, archives, tableLength, blocked)
            };
            return _snapshot;
        }
        catch (Win32Exception e)
        {
            throw new ScanException($"无法读取根目录或验证存储位置。{Win.Reason(e.NativeErrorCode)}（{e.NativeErrorCode}）。", e);
        }
        finally
        {
            while (_frames.TryPop(out var frame)) frame.Handle.Dispose();
            _visited.Clear();
        }
    }

    private void Walk(SafeFileHandle root)
    {
        var buffer = new byte[64 * 1024];
        _frames.Push(new(0, root));
        ReadFolder(_frames.Peek(), buffer);
        while (_frames.TryPeek(out var frame))
        {
            _ct.ThrowIfCancellationRequested();
            var children = _snapshot.Folders[frame.Folder].Children;
            if (children == null || frame.Child >= children.Count)
            {
                _frames.Pop();
                if (frame.Folder != 0) frame.Handle.Dispose();
                continue;
            }
            int index = children[frame.Child++];
            var folder = _snapshot.Folders[index];
            SafeFileHandle? handle = null;
            try
            {
                handle = Win.Child(frame.Handle, folder.Name, true);
                var id = Win.Id(handle);
                var basic = Win.AttributesOf(handle);
                if (id.Volume != _serial || id.Key != folder.Key || id.Key == default || basic.Created != folder.Created ||
                    Win.Exclusion(basic.Flags) != null || !_visited.Add(id.Key))
                    throw new Win32Exception(1006);
                _frames.Push(new(index, handle));
                handle = null;
                ReadFolder(_frames.Peek(), buffer);
            }
            catch (Win32Exception e)
            {
                _snapshot.AddGap(index, new(_snapshot.FolderPath(index), true, Win.Reason(e.NativeErrorCode), e.NativeErrorCode));
            }
            finally { handle?.Dispose(); }
        }
    }

    private unsafe void ReadFolder(Frame frame, byte[] bytes)
    {
        Report(frame.Folder, "正在读取目录");
        fixed (byte* buffer = bytes)
        {
            while (Win.Next(frame.Handle, buffer, bytes.Length))
            {
                int offset = 0, count = 0;
                while (true)
                {
                    _ct.ThrowIfCancellationRequested();
                    if (offset > bytes.Length - sizeof(Win.DirectoryEntry)) throw new Win32Exception(13);
                    var item = (Win.DirectoryEntry*)(buffer + offset);
                    if (item->NameBytes == 0 || item->NameBytes % 2 != 0 ||
                        item->NameBytes > bytes.Length - offset - sizeof(Win.DirectoryEntry))
                        throw new Win32Exception(13);
                    var name = new ReadOnlySpan<char>(item + 1, (int)item->NameBytes / 2);
                    if (!name.SequenceEqual(".") && !name.SequenceEqual(".."))
                    {
                        if (!Win.ValidName(name)) throw new Win32Exception(123);
                        _offsets[count++] = offset;
                    }
                    if (item->Next == 0) break;
                    if (item->Next < sizeof(Win.DirectoryEntry) + item->NameBytes || item->Next > bytes.Length - offset)
                        throw new Win32Exception(13);
                    offset += (int)item->Next;
                }

                // The pinned enumeration page is read-only until all probes have
                // joined. Only the scanner thread appends metadata, in directory order.
                nint address = (nint)buffer;
                void Probe(int k)
                {
                    _ct.ThrowIfCancellationRequested();
                    var item = (Win.DirectoryEntry*)(address + _offsets[k]);
                    if ((item->Flags & Win.DirectoryFlag) != 0 || Win.Exclusion(item->Flags) != null) return;
                    var name = new ReadOnlySpan<char>(item + 1, (int)item->NameBytes / 2);
                    try
                    {
                        using var file = Win.Child(frame.Handle, name, false);
                        _results[k] = (Win.ReadFile(file, _serial, item->Key, item->Created), 0);
                    }
                    catch (Win32Exception e)
                    {
                        _results[k] = (new FileRow { Key = item->Key, Created = item->Created, Written = item->Written,
                            Attributes = item->Flags, Size = -1, Logical = Math.Max(-1, item->Length) }, e.NativeErrorCode);
                    }
                }
                if (count >= 24) Parallel.For(0, count, _readers, Probe);
                else for (int k = 0; k < count; k++) Probe(k);
                for (int k = 0; k < count; k++)
                {
                    var item = (Win.DirectoryEntry*)(buffer + _offsets[k]);
                    var name = new ReadOnlySpan<char>(item + 1, (int)item->NameBytes / 2);
                    ReadEntry(frame, *item, name, _results[k]);
                    _processed++;
                }
                Report(frame.Folder, "正在读取文件属性");
            }
        }
    }

    private void ReadEntry(Frame frame, Win.DirectoryEntry entry, ReadOnlySpan<char> name, (FileRow Row, int Error) result)
    {
        bool directory = (entry.Flags & Win.DirectoryFlag) != 0;
        int parent = frame.Folder;
        string? skip = Win.Exclusion(entry.Flags);
        if (directory && _storageKey != default && entry.Key == _storageKey)
        {
            skip = HistoryStore.ExclusionReason;
            _excludedStorage = true;
        }
        if (skip != null)
        {
            _snapshot.AddGap(parent, new(Format.PathOf(_snapshot.FolderPath(parent), name.ToString()), directory, skip, 0, true));
            return;
        }
        if (directory)
        {
            var node = _snapshot.Folders[_snapshot.AddFolder(parent, name.ToString())];
            node.Created = entry.Created;
            node.Written = entry.Written;
            node.Key = entry.Key;
            return;
        }
        if (result.Row.Size < 0)
            _snapshot.AddGap(parent, new(Format.PathOf(_snapshot.FolderPath(parent), name.ToString()), false,
                result.Error == 0 ? "无法确认实际分配量" : Win.Reason(result.Error), result.Error));
        int index = _snapshot.Add(parent, name, result.Row);
        if (result.Error is 5 or 32 or 33 && result.Row.Size < 0)
            _blocked.Note(index, result.Row, entry.Allocation);
    }

    private FileRow? Retry(int i)
    {
        _ct.ThrowIfCancellationRequested();
        try
        {
            ref readonly var f = ref _snapshot.File(i);
            using var h = FileLocation.Open(_root, _snapshot.FilePath(i), false, _serial);
            return Win.ReadFile(h, _serial, f.Key, f.Created);
        }
        catch (Exception e) when (e is Win32Exception or ScanException) { return null; }
    }

    private void Report(int index, string step, bool force = false)
    {
        if (_progress == null || (!force && _throttle.ElapsedMilliseconds < 160)) return;
        _throttle.Restart();
        _progress(new(_processed, _snapshot.Gaps.Count, Path.Combine(_root, _snapshot.FolderPath(index)), step));
    }
}

// A menu can outlive the current map or playback frame. Keep only the
// original item's identity and path, without retaining a whole snapshot.
public sealed record ExplorerTarget(ScanInfo Info, string Relative, bool Directory, FileKey Key, long Created)
{
    public static ExplorerTarget From(Snapshot scan, Node node) =>
        new(scan.Info, node.Path(scan), node.Directory, node.Key(scan), node.Created(scan));

    public string Folder => Info.Volume.Root + (Directory ? Relative : Format.Parent(Relative));
    public string? File => Directory ? null : Info.Volume.Root + Relative;
    public string? Unavailable => Info.Demo ? "模拟数据没有对应的本机文件。" :
        Key == default || Created <= 0 ? "记录缺少文件标识，请重新扫描。" : null;
}

public static class FileLocation
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string path, nint context, out nint pidl, uint flags, out uint attributes);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint pidl, uint count, nint children, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint ShellExecuteW(nint owner, string verb, string path, string? parameters, string? workingDirectory, int show);
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    internal static SafeFileHandle Open(string root, string relative, bool directory, ulong serial)
    {
        var parts = relative.Split('\\');
        var handle = Win.Root(root, false);
        try
        {
            if (relative.Length == 0 && directory) return handle;
            for (int i = 0; i < parts.Length; i++)
            {
                var next = Win.Child(handle, parts[i], i < parts.Length - 1 || directory, false);
                handle.Dispose();
                handle = next;
                if (Win.Id(handle).Volume != serial || Win.Exclusion(Win.AttributesOf(handle).Flags) != null)
                    throw new ScanException("此路径的卷或链接状态已变化。");
            }
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static void Check(string root, string relative, bool directory, FileKey key, long created, ulong serial)
    {
        if (key == default || created <= 0) throw new ScanException("原记录缺少可靠的文件身份。");
        using var handle = Open(root, relative, directory, serial);
        var meta = Win.AttributesOf(handle);
        if (Win.Id(handle).Key != key || meta.Created != created || directory != ((meta.Flags & Win.DirectoryFlag) != 0))
            throw new ScanException("原文件已不在这个位置，现有文件与记录不一致。");
    }

    // Never execute a file. Only a verified directory can reach the explore
    // verb. A full item PIDL and count zero select a file in its parent.
    public static void Reveal(ExplorerTarget target) =>
        Reveal(target, path => ShellExecuteW(0, "explore", path, null, null, 1) > 32,
            pidl => SHOpenFolderAndSelectItems(pidl, 0, 0, 0) >= 0);

    internal static void Reveal(ExplorerTarget target, Func<string, bool> openFolder, Func<nint, bool> selectFile)
    {
        if (target.Unavailable is { } reason) throw new ScanException(reason);
        var (info, relative, directory, key, created) = target;
        var volume = Volumes.Verify(info.Volume);
        if (!(directory && relative.Length == 0) &&
            relative.Split('\\').Any(x => !Win.ValidName(x) || x.EndsWith('.') || x.EndsWith(' ')))
            throw new ScanException("资源管理器不能安全解析这个路径，请复制历史路径。");
        const uint apartmentThreaded = 2, disableOle1Dde = 4;
        if (CoInitializeEx(0, apartmentThreaded | disableOle1Dde) < 0)
            throw new ScanException("无法初始化 Windows 资源管理器。");
        try
        {
            using var root = Win.Root(volume.Root, false);
            ulong serial = Win.Id(root).Volume;
            Check(volume.Root, relative, directory, key, created, serial);
            var path = volume.Root + relative;
            nint pidl = 0;
            try
            {
                if (!directory && (SHParseDisplayName(path, 0, out pidl, 0, out _) < 0 || pidl == 0))
                    throw new ScanException("资源管理器无法解析这个路径，可复制路径。");
                Volumes.Verify(volume);
                Check(volume.Root, relative, directory, key, created, serial);
                if (!(directory ? openFolder(path) : selectFile(pidl)))
                    throw new ScanException("资源管理器无法打开此位置，请检查访问权限或复制路径。");
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        catch (Win32Exception) { throw new ScanException("这个路径已变化或无法访问，请重新扫描。"); }
        finally { CoUninitialize(); }
    }
}
