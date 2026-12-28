namespace DiskTrace.Core;

[Flags]
public enum EventKind { None = 0, Appear = 1, Disappear = 2, Move = 4, Links = 8, Grow = 16, Shrink = 32, Unknown = 64 }
public enum ChangeFilter { All, Increase, Decrease, Paths, Unknown, Pending, Known }

public readonly record struct Change(int Old, int New, EventKind Kind, long? Delta, string? Reason = null)
{
    public bool HasPathChange => (Kind & (EventKind.Move | EventKind.Links)) != 0;
    public string Label
    {
        get
        {
            if (Kind == EventKind.Unknown) return "不可比";
            if (Kind == EventKind.Appear) return "新增";
            if (Kind == EventKind.Disappear) return "消失";
            string path = Kind.HasFlag(EventKind.Move) ? "路径变化" : Kind.HasFlag(EventKind.Links) ? "别名变化" : "";
            string size = Delta > 0 ? "增长" : Delta < 0 ? "缩小" : "";
            return path.Length == 0 ? size : size.Length == 0 ? path : path + " · " + size;
        }
    }
}

public sealed class Contribution(string path)
{
    public string Path { get; } = path;
    public List<Change> Changes { get; } = [];
    public long Gain { get; private set; }
    public long Loss { get; private set; }
    public int Unknown { get; private set; }
    public long? Net => Unknown == Changes.Count ? null : Gain - Loss;
    public void Add(Change change)
    {
        Changes.Add(change);
        if (change.Delta is not { } d) Unknown++;
        else if (d > 0) Gain += d;
        else Loss -= d;
    }

    internal static int Compare(Contribution x, Contribution y)
    {
        static int Rank(long? n) => n switch { > 0 => 0, < 0 => 1, 0 => 2, _ => 3 };
        int order = Rank(x.Net).CompareTo(Rank(y.Net));
        if (order != 0) return order;
        order = Math.Abs(y.Net ?? 0).CompareTo(Math.Abs(x.Net ?? 0));
        return order != 0 ? order : string.CompareOrdinal(x.Path, y.Path);
    }
}

public sealed class Report(Snapshot a, Snapshot b)
{
    public Snapshot A { get; } = a;
    public Snapshot B { get; } = b;
    public string Status { get; internal set; } = "blocked";
    public string? Reason { get; internal set; }
    public long? D { get; internal set; }
    public long? G { get; internal set; }
    public long? L { get; internal set; }
    public long? N => G - L;
    public long? U => D - N;
    public ResidualAnalysis? Residual { get; internal set; }
    public int Comparable { get; internal set; }
    public int Unknown { get; internal set; }
    public List<Contribution> Groups { get; } = [];
    public FileKey Key(Change c) => c.New >= 0 ? B.File(c.New).Key : A.File(c.Old).Key;
    public string Path(Change c) => c.New >= 0 ? B.FilePath(c.New) : A.FilePath(c.Old);
    public long Known(IReadOnlySet<FileKey> known) => Groups.SelectMany(g => g.Changes)
        .Where(c => c.Delta > 0 && known.Contains(Key(c))).Sum(c => c.Delta!.Value);

    public List<Contribution> Filter(ChangeFilter filter, IReadOnlySet<FileKey> known, CancellationToken ct = default)
    {
        if (filter == ChangeFilter.All) return Groups;
        var result = new List<Contribution>();
        foreach (var group in Groups)
        {
            ct.ThrowIfCancellationRequested();
            Contribution? subset = null;
            foreach (var c in group.Changes)
            {
                bool keep = filter switch
                {
                    ChangeFilter.Increase => c.Delta > 0,
                    ChangeFilter.Decrease => c.Delta < 0,
                    ChangeFilter.Paths => c.HasPathChange,
                    ChangeFilter.Unknown => c.Delta == null,
                    ChangeFilter.Known => c.Delta > 0 && known.Contains(Key(c)),
                    ChangeFilter.Pending => c.Delta > 0 && !known.Contains(Key(c)),
                    _ => true
                };
                if (keep) (subset ??= new(group.Path)).Add(c);
            }
            if (subset != null) result.Add(subset);
        }
        result.Sort(Contribution.Compare);
        return result;
    }

    public long? FolderContribution(string path)
    {
        if (N == null) return null;
        long total = 0;
        bool any = false, comparable = false;
        foreach (var g in Groups)
        {
            if (!Format.Under(g.Path, path)) continue;
            any = true;
            if (g.Net is { } n) { total += n; comparable = true; }
        }
        return any && !comparable ? null : total;
    }
}

public static class Comparison
{
    // The complete gap component must match. "A" must never mask "AA".
    public sealed class GapIndex
    {
        readonly Dictionary<string, Gap> _gaps = new(StringComparer.OrdinalIgnoreCase);
        public GapIndex(Snapshot s, Snapshot? other = null, CancellationToken ct = default)
        {
            foreach (var gap in s.Gaps) _gaps.TryAdd(gap.Path.TrimEnd('\\'), gap);
            if (other == null || _gaps.Count == 0) return;

            // If the directory carrying a gap moved, its old descendants are
            // still unobserved. Translate only the affected prefixes, never
            // the per-file data. A skipped child may have no ID of its own.
            var affected = new Dictionary<FileKey, int>();
            for (int i = 1; i < s.Folders.Count; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                var f = s.Folders[i];
                if (f.Gaps > 0 && f.Created > 0 && f.Key != default && !affected.TryAdd(f.Key, i))
                    affected[f.Key] = -1;
            }
            if (affected.Count == 0) return;
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 1; i < other.Folders.Count; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                var f = other.Folders[i];
                if (affected.TryGetValue(f.Key, out int index) && index > 0 && s.Folders[index].Created == f.Created)
                {
                    var path = s.FolderPath(index);
                    var translated = other.FolderPath(i);
                    if (path != translated) paths.TryAdd(path, translated);
                }
            }
            if (paths.Count == 0) return;
            foreach (var gap in s.Gaps)
            {
                ct.ThrowIfCancellationRequested();
                string path = gap.Path.TrimEnd('\\');
                for (string prefix = gap.Directory ? path : Format.Parent(path); prefix.Length != 0; prefix = Format.Parent(prefix))
                {
                    if (!paths.TryGetValue(prefix, out var mapped)) continue;
                    _gaps.TryAdd(mapped + path[prefix.Length..], gap);
                    break;
                }
            }
        }

        public Gap? Find(string file)
        {
            if (_gaps.Count == 0) return null;
            if (_gaps.TryGetValue(file, out var item)) return item;
            int end = file.Length;
            while (end > 0 && (end = file.LastIndexOf('\\', end - 1)) >= 0)
                if (_gaps.TryGetValue(file[..end], out item) && item.Directory) return item;
            return _gaps.GetValueOrDefault("");
        }
    }

    public static Report Compare(Snapshot a, Snapshot b, CancellationToken ct = default)
    {
        var report = new Report(a, b) { Reason = a.Info.BlockReason(b.Info) };
        if (report.Reason != null) return report;
        report.D = a.Info.FreeDecreaseTo(b.Info);
        var gapsA = new GapIndex(a, b, ct);
        var gapsB = new GapIndex(b, a, ct);
        HashSet<FileKey>? directoriesA = null, directoriesB = null;
        var groups = new Dictionary<string, Contribution>(StringComparer.Ordinal);
        var aGroups = new Dictionary<int, Contribution>();
        var bGroups = new Dictionary<int, Contribution>();
        // Cache only folder identities actually encountered, never a path string per unchanged file.
        var parents = new int[a.Folders.Count];
        Array.Fill(parents, -1);
        parents[0] = 0;
        bool SamePath(int first, int second)
        {
            if (!a.NameSpan(first).SequenceEqual(b.NameSpan(second))) return false;
            int left = a.File(first).Parent, right = b.File(second).Parent;
            if (parents[left] == right) return true;
            int x = left, y = right;
            while (x > 0 && y > 0 && parents[x] != y)
            {
                if (a.Folders[x].Name != b.Folders[y].Name) return false;
                x = a.Folders[x].Parent;
                y = b.Folders[y].Parent;
            }
            if (parents[x] != y) return false;
            parents[left] = right;
            return true;
        }

        void Record(Change change)
        {
            if (change.Kind == EventKind.None) return;
            if (change.Delta == null) report.Unknown++;
            var (s, cache, index) = change.New >= 0 ? (b, bGroups, change.New) : (a, aGroups, change.Old);
            int parent = s.File(index).Parent;
            if (!cache.TryGetValue(parent, out var group))
            {
                var path = s.FolderPath(parent);
                if (!groups.TryGetValue(path, out group)) groups.Add(path, group = new Contribution(path));
                cache[parent] = group;
            }
            group.Add(change);
        }

        long gain = 0, loss = 0;
        int p = 0, q = 0;
        while (p < a.Count || q < b.Count)
        {
            ct.ThrowIfCancellationRequested();
            int i = p < a.Count ? a.Order[p] : -1;
            int j = q < b.Count ? b.Order[q] : -1;
            if (i >= 0 && a.File(i).Key == default) { Record(new(i, -1, EventKind.Unknown, null, "起点缺少可靠标识")); p++; continue; }
            if (j >= 0 && b.File(j).Key == default) { Record(new(-1, j, EventKind.Unknown, null, "终点缺少可靠标识")); q++; continue; }
            int comparison = i < 0 ? 1 : j < 0 ? -1 : a.File(i).Key.CompareTo(b.File(j).Key);
            if (comparison < 0) j = -1;
            if (comparison > 0) i = -1;
            int p0 = p, q0 = q;
            if (i >= 0) { do { p++; } while (p < a.Count && a.Alias(a.Order[p])); }
            if (j >= 0) { do { q++; } while (q < b.Count && b.Alias(b.Order[q])); }

            string? unknown = null;
            EventKind kind = EventKind.None;
            if ((i >= 0 && (a.File(i).Size < 0 || a.File(i).Created <= 0)) ||
                (j >= 0 && (b.File(j).Size < 0 || b.File(j).Created <= 0)))
            {
                var oldGap = i >= 0 && a.File(i).Size < 0 ? gapsA.Find(a.FilePath(i)) : null;
                var newGap = j >= 0 && b.File(j).Size < 0 ? gapsB.Find(b.FilePath(j)) : null;
                unknown = (oldGap, newGap) switch
                {
                    ({ } left, { } right) when left.Detail == right.Detail => "两端均" + left.Detail,
                    ({ } left, { } right) => $"起点 · {left.Detail}，终点 · {right.Detail}",
                    ({ } left, null) => "起点 · " + left.Detail,
                    (null, { } right) => "终点 · " + right.Detail,
                    _ => "缺少可靠的分配量或创建时间"
                };
            }
            else if (i >= 0 && j >= 0)
            {
                if (a.File(i).Created != b.File(j).Created) unknown = "相同标识的创建时间冲突，可能已被复用";
                else if (p - p0 == 1 && q - q0 == 1)
                {
                    if (!SamePath(i, j))
                    {
                        bool visible = gapsB.Find(a.FilePath(i)) == null && gapsA.Find(b.FilePath(j)) == null;
                        if (visible) kind |= a.File(i).Links > 1 || b.File(j).Links > 1 ? EventKind.Links : EventKind.Move;
                    }
                }
                else
                {
                    // Two sorted alias lists. Prefer the first exact path visible on both sides.
                    int x = p0, y = q0;
                    bool shared = false;
                    while (x < p || y < q)
                    {
                        int oldPath = x < p ? a.Order[x] : -1, newPath = y < q ? b.Order[y] : -1;
                        int cmp = oldPath < 0 ? 1 : newPath < 0 ? -1 : SamePath(oldPath, newPath) ? 0 :
                            string.CompareOrdinal(a.FilePath(oldPath), b.FilePath(newPath));
                        if (cmp == 0 && !shared) { i = oldPath; j = newPath; shared = true; }
                        if (cmp < 0 && gapsB.Find(a.FilePath(oldPath)) == null) kind |= EventKind.Links;
                        if (cmp > 0 && gapsA.Find(b.FilePath(newPath)) == null) kind |= EventKind.Links;
                        if (cmp <= 0) x++;
                        if (cmp >= 0) y++;
                    }
                }
            }
            else
            {
                bool added = i < 0;
                var s = added ? b : a;
                var otherGaps = added ? gapsA : gapsB;
                var directories = added ? directoriesA ??= a.Folders.Select(f => f.Key).ToHashSet()
                    : directoriesB ??= b.Folders.Select(f => f.Key).ToHashSet();
                if (directories.Contains(s.File(added ? j : i).Key)) unknown = "相同标识的对象类型发生冲突";
                int begin = added ? q0 : p0, end = added ? q : p;
                for (int k = begin; k < end; k++)
                {
                    int index = s.Order[k];
                    if (otherGaps.Find(s.FilePath(index)) is { } gap)
                    {
                        unknown = (added ? "起点" : "终点") + "未覆盖此位置 · " + gap.Detail;
                        break;
                    }
                    if (s.File(index).Links > end - begin)
                    {
                        unknown = "未能覆盖全部硬链接，无法确认对象是否出现或消失";
                        break;
                    }
                }
                kind = added ? EventKind.Appear : EventKind.Disappear;
            }

            if (unknown != null) { Record(new(i, j, EventKind.Unknown, null, unknown)); continue; }
            long delta = (j >= 0 ? b.File(j).Size : 0) - (i >= 0 ? a.File(i).Size : 0);
            if (i >= 0 && j >= 0) kind |= delta > 0 ? EventKind.Grow : delta < 0 ? EventKind.Shrink : EventKind.None;
            report.Comparable++;
            if (delta > 0) gain += delta; else loss -= delta;
            if (kind != EventKind.None) Record(new(i, j, kind, delta));
        }

        report.Groups.AddRange(groups.Values);
        foreach (var g in report.Groups)
            g.Changes.Sort((x, y) => Nullable.Compare(y.Delta, x.Delta));
        report.Groups.Sort(Contribution.Compare);
        if (report.Comparable == 0 && (report.Unknown > 0 || a.Gaps.Count > 0 || b.Gaps.Count > 0))
        {
            report.Status = "noComparable";
            report.Reason = "没有可比文件，无法计算文件净变化和差额。";
            return report;
        }
        report.G = gain;
        report.L = loss;
        report.Status = report.D == null ? "filesOnly" : "ok";
        if (report.D == null) report.Reason = "卷容量改变或读数缺失，仅展示可比文件。";
        else report.Residual = new(report, ct);
        return report;
    }
}
