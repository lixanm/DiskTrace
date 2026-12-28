using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace DiskTrace.Core;

public sealed record ArchiveObservation(uint Serial, long Created, long Written, long Allocation);
public sealed record HistoryEntry(ScanInfo Info, long Bytes, ArchiveObservation? Archive = null);
public sealed record HistoryState(List<HistoryEntry> Records, long Bytes, int Damaged, int LeftOver, long Budget)
{
    public List<ScanInfo> For(string key) => Records.Where(x => x.Info.Volume.Key == key)
        .Select(x => x.Info).OrderByDescending(x => x.End).ToList();
}

public sealed record Deletion(int Removed, int Failed, long BytesBefore, long BytesAfter);
public sealed record Publication(HistoryState State, int Rotated, int CleanupFailures);
public sealed record Preferences
{
    public bool DarkMode { get; set; }
    public string? SelectedVolume { get; set; }
    public Dictionary<string, DailyPlan> Daily { get; set; } = [];
    public DailyPlan Plan(string key) => Daily.GetValueOrDefault(key) ?? new();
}

public sealed record DailyPlan(bool Enabled = false, bool Paused = false, DateTimeOffset? RetryAfter = null)
{
    public DateTimeOffset? Next(ScanInfo? latest)
    {
        if (!Enabled || Paused || latest == null) return null;
        var due = latest.End.AddHours(24);
        return RetryAfter.HasValue && RetryAfter.Value > due ? RetryAfter : due;
    }

    public bool Due(ScanInfo? latest, DateTimeOffset now, bool busy) =>
        !busy && Next(latest) is { } time && time <= now;

    public DailyPlan Delay(DateTimeOffset now) => this with { RetryAfter = now.AddHours(24) };
}

public static class HistorySearch
{
    public sealed record Match(ScanInfo Info, long Difference);
    public sealed record Result(List<Match> Matches, long? Minimum, long? Maximum, bool Outside);
    public static Result Find(IEnumerable<ScanInfo> records, ScanInfo end, long target)
    {
        if (target < 0) throw new ArgumentOutOfRangeException(nameof(target));
        var matches = records.Where(x => x.FreeDecreaseTo(end) != null)
            .Select(x => new Match(x, x.Volume.Space.Free!.Value - target))
            .OrderBy(x => Math.Abs(x.Difference)).ThenByDescending(x => x.Info.End).ToList();
        var min = matches.Min(x => x.Info.Volume.Space.Free);
        var max = matches.Max(x => x.Info.Volume.Space.Free);
        return new(matches.Take(3).ToList(), min, max, target < min || target > max);
    }
}

public sealed class HistoryStore
{
    internal const string ExclusionReason = "盘迹的本地历史和暂存目录";
    public const int Keep = 7;
    public const long DefaultBudget = 1L << 30;
    public const long Reserve = 64L << 20;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskTrace", "History");
    public string Location { get; }
    public long Budget { get; }
    private readonly object _writer = new();
    private readonly Func<long> _available;
    private const string PreferencesFile = "preferences.json";
    private string SettingsPath => Path.Combine(Location, PreferencesFile);

    public HistoryStore() : this(DefaultPath) { }
    internal HistoryStore(string location, long budget = DefaultBudget, Func<long>? available = null)
    {
        Location = Path.GetFullPath(location);
        Budget = budget;
        _available = available ?? (() => new DriveInfo(Path.GetPathRoot(Location)!).AvailableFreeSpace);
        var folder = Directory.CreateDirectory(Location);
        if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new ScanException("历史目录是链接，无法安全写入。");
        if (Location == DefaultPath)
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            using var identity = WindowsIdentity.GetCurrent();
            foreach (var sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(security);
        }
        Recover();
    }

    private string FileOf(Guid id) => Path.Combine(Location, id.ToString("N") + ".dtr");
    private string Pair(Guid a, Guid b) => Path.Combine(Location, $"{a:N}_{b:N}.known");
    private string Staging() => Path.Combine(Location, Guid.NewGuid().ToString("N") + ".stage");

    private IEnumerable<string> Owned(string extension)
    {
        foreach (var name in Directory.EnumerateFiles(Location, "*" + extension, SearchOption.TopDirectoryOnly))
        {
            if (!string.Equals(Path.GetExtension(name), extension, StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = Path.GetFileNameWithoutExtension(name).Split('_');
            if (parts.Length != (extension == ".known" ? 2 : 1) || parts.Any(p => !Guid.TryParseExact(p, "N", out _))) continue;
            if ((File.GetAttributes(name) & FileAttributes.ReparsePoint) == 0) yield return name;
        }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return !File.Exists(path); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }

    internal void Recover()
    {
        lock (_writer)
        {
            foreach (var stage in Owned(".stage")) TryDelete(stage);
            foreach (var marks in Owned(".known"))
                if (Path.GetFileNameWithoutExtension(marks).Split('_').Any(k => !File.Exists(FileOf(Guid.ParseExact(k, "N")))))
                    TryDelete(marks);
            // A crash immediately after the atomic rename can only leave an extra complete record.
            var history = List();
            foreach (var group in history.Records.GroupBy(r => r.Info.Volume.Key))
                foreach (var item in group.OrderByDescending(r => r.Info.End).Skip(Keep))
                    RemoveOne(item.Info.Id);
        }
    }

    private static long Occupied(string path)
    {
        try
        {
            using var handle = Win.Root(path, false);
            var info = Win.SizeOf(handle);
            return Math.Max(0, info.Allocation);
        }
        catch (Exception e) when (e is Win32Exception or IOException) { return new FileInfo(path).Length; }
    }

    private static ArchiveObservation? ObserveArchive(SafeFileHandle handle, ulong? serial = null)
    {
        var id = Win.Id(handle);
        var basic = Win.AttributesOf(handle);
        if (serial.HasValue && id.Volume != serial || Win.Exclusion(basic.Flags) != null ||
            (basic.Flags & Win.DirectoryFlag) != 0 || id.Key == default) return null;
        var row = Win.ReadFile(handle, id.Volume, id.Key, basic.Created);
        // Never double-count a hard link that might also be in the file scan.
        return row.Links == 1 && row.Size >= 0
            ? new(unchecked((uint)id.Volume), basic.Created, basic.Written, row.Size) : null;
    }

    internal static long? ArchiveBytes(string location, FileKey expected, ulong serial, CancellationToken ct)
    {
        try
        {
            using var folder = Win.Root(location);
            var id = Win.Id(folder);
            if (id.Volume != serial || id.Key != expected || expected == default ||
                Win.Exclusion(Win.AttributesOf(folder).Flags) != null) return null;
            long bytes = 0;
            foreach (string path in Directory.EnumerateFiles(location, "*.dtr", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                if (!Path.GetExtension(path).Equals(".dtr", StringComparison.OrdinalIgnoreCase) ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) continue;
                using var handle = Win.Child(folder, Path.GetFileName(path), false);
                if (ObserveArchive(handle, serial) is not { } observed) return null;
                bytes += observed.Allocation;
            }
            return bytes;
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or OverflowException)
        { return null; } // An optional counter must not fail a scan.
    }

    public HistoryState List()
    {
        var records = new List<HistoryEntry>();
        int damaged = 0, left = 0;
        long total = 0;
        foreach (var path in Owned(".dtr"))
        {
            try
            {
                long bytes = Occupied(path);
                total += bytes;
                using var stream = OpenRead(path);
                var header = SnapshotCodec.Header(stream);
                if (header.Id != Guid.ParseExact(Path.GetFileNameWithoutExtension(path), "N")) throw new InvalidDataException();
                ArchiveObservation? archive = null;
                try { archive = ObserveArchive(stream.SafeFileHandle); }
                catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException) { }
                records.Add(new(header, bytes, archive));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
            { damaged++; }
        }
        foreach (string other in Owned(".known").Concat(Owned(".stage")))
        {
            try { total += Occupied(other); if (other.EndsWith(".stage")) left++; }
            catch (IOException) { left++; }
        }
        if (File.Exists(SettingsPath)) total += Occupied(SettingsPath);
        return new(records.OrderByDescending(x => x.Info.End).ToList(), total, damaged, left, Budget);
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.SequentialScan);

    public Snapshot Load(ScanInfo info, CancellationToken token = default)
    {
        try
        {
            using var file = OpenRead(FileOf(info.Id));
            return SnapshotCodec.Read(file, info, token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or OverflowException)
        { throw new ScanException("这份记录无法读取或校验失败。请改选历史或重新扫描。", e); }
    }

    private void SpaceCheck(long projected, long extra = 0)
    {
        if (projected > Budget) throw new ScanException("历史空间预算不足，本次记录未保存。之前的历史仍在，请先管理历史。");
        if (_available() < Reserve + extra) throw new ScanException("保存位置的剩余空间不足，本次未保存。请预留至少 64 MiB 后重试。");
    }

    public void Preflight(Volume selected)
    {
        var state = List();
        var records = state.Records.Where(x => x.Info.Volume.Key == selected.Key).ToList();
        SpaceCheck(state.Bytes - records.Skip(Keep - 1).Sum(x => x.Bytes) + 4096,
            Math.Min(records.FirstOrDefault()?.Bytes ?? 0, 8L << 20));
    }

    public Publication Publish(Snapshot s, CancellationToken ct = default)
    {
        lock (_writer)
        {
            ct.ThrowIfCancellationRequested();
            if (!s.Info.Published || s.Info.Demo || s.Info.EntryCount != s.Count || s.Info.FolderCount != s.Folders.Count)
                throw new ScanException("不能保存这份记录。");
            var state = List();
            var volume = state.Records.Where(x => x.Info.Volume.Key == s.Info.Volume.Key).ToList();
            if (volume.Count > 0 && volume[0].Info.End >= s.Info.End)
                throw new ScanException("系统时间早于上次扫描。请核对电脑时间后重试。");
            var expired = volume.Skip(Keep - 1).ToList();
            long retained = state.Bytes - expired.Sum(x => x.Bytes);
            SpaceCheck(retained + 4096);
            string temp = Staging();
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 128 * 1024))
                {
                    SnapshotCodec.Write(s, file, bytes => SpaceCheck(retained + bytes), ct);
                    SnapshotCodec.Verify(file, s.Info, ct);
                    SpaceCheck(retained + Win.SizeOf(file.SafeFileHandle).Allocation);
                }
                Volumes.Verify(s.Info.Volume);
                ct.ThrowIfCancellationRequested();
                File.Move(temp, FileOf(s.Info.Id));
            }
            finally { TryDelete(temp); }
            int removed = 0, errors = 0;
            foreach (var item in expired)
            {
                if (RemoveOne(item.Info.Id)) removed++; else errors++;
            }
            return new(List(), removed, errors);
        }
    }

    private bool RemoveOne(Guid id)
    {
        bool cleaned = TryDelete(FileOf(id));
        if (!cleaned) return false;
        foreach (var file in Owned(".known"))
            if (Path.GetFileNameWithoutExtension(file).Split('_').Contains(id.ToString("N"), StringComparer.OrdinalIgnoreCase))
                cleaned &= TryDelete(file);
        return cleaned;
    }

    public Deletion Delete(IEnumerable<Guid> ids, bool all = false)
    {
        lock (_writer)
        {
            var history = List();
            var requested = ids.ToHashSet();
            var valid = history.Records.Where(x => all || requested.Contains(x.Info.Id)).ToList();
            int errors = 0;
            foreach (var row in valid) if (!RemoveOne(row.Info.Id)) errors++;
            if (all)
            {
                foreach (var file in Owned(".stage").Concat(Owned(".known")).Concat(Owned(".dtr")))
                    if (!TryDelete(file)) errors++;
                if (!TryDelete(SettingsPath)) errors++;
            }
            var after = List();
            return new(history.Records.Count - after.Records.Count, errors, history.Bytes, after.Bytes);
        }
    }

    private static T? ReadJson<T>(string file)
    {
        if (!File.Exists(file)) return default;
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new ScanException("本地配置不能使用链接。");
        using var input = OpenRead(file);
        try { return JsonSerializer.Deserialize<T>(input); }
        catch (JsonException e) { throw new ScanException("本地设置或标记已损坏，无法读取。", e); }
    }

    private void WriteJson<T>(string file, T data)
    {
        lock (_writer)
        {
            string temp = Staging();
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, data);
                    output.Flush(true);
                }
                if (file != SettingsPath)
                    SpaceCheck(List().Bytes - (File.Exists(file) ? Occupied(file) : 0));
                File.Move(temp, file, true);
            }
            finally { TryDelete(temp); }
        }
    }

    // Read only the small existing preferences before displaying the first
    // window. Do not create the history directory or touch snapshots here.
    public static bool StartupDarkMode() => StartupDarkMode(DefaultPath);

    internal static bool StartupDarkMode(string location)
    {
        try
        {
            if (!Directory.Exists(location) || File.GetAttributes(location).HasFlag(FileAttributes.ReparsePoint)) return false;
            return ReadJson<Preferences>(Path.Combine(location, PreferencesFile))?.DarkMode ?? false;
        }
        catch (Exception e) when (e is ScanException or IOException or UnauthorizedAccessException) { return false; }
    }

    public Preferences Settings()
    {
        var settings = ReadJson<Preferences>(SettingsPath) ?? new Preferences();
        if (settings.Daily == null || settings.Daily.Values.Any(p => p == null))
            throw new ScanException("本地每日记录设置已损坏。");
        return settings;
    }
    public void Save(Preferences preferences) => WriteJson(SettingsPath, preferences);
    public HashSet<FileKey> Known(Report r) => ReadJson<HashSet<FileKey>>(Pair(r.A.Info.Id, r.B.Info.Id)) ?? [];
    public void Mark(Report r, IReadOnlySet<FileKey> keys)
    {
        lock (_writer)
        {
            if (r.A.Info.BlockReason(r.B.Info) != null || !File.Exists(FileOf(r.A.Info.Id)) || !File.Exists(FileOf(r.B.Info.Id)))
                throw new ScanException("历史组合已失效，请重新选择。");
            var selected = r.Groups.SelectMany(g => g.Changes).Where(c => c.Delta > 0 && keys.Contains(r.Key(c))).Select(r.Key).ToHashSet();
            var path = Pair(r.A.Info.Id, r.B.Info.Id);
            if (selected.Count == 0) File.Delete(path); else WriteJson(path, selected);
        }
    }
}
