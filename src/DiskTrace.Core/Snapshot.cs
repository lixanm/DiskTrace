using System.Collections;
using System.Runtime.InteropServices;

namespace DiskTrace.Core;

// Fixed pages keep the large arrays stable during a scan. NTFS names are preserved
// as UTF-16 code units, including case, without a managed string per file.
internal sealed class NamePool
{
    const int PageSize = 1 << 16;
    internal readonly List<char[]> Pages = [];
    internal int Tail;

    public int Add(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > 32767) throw new InvalidDataException();
        if (Pages.Count == 0 || Tail + value.Length + 1 > PageSize)
        {
            Pages.Add(new char[PageSize]);
            Tail = 0;
        }
        int pos = (Pages.Count - 1) * PageSize + Tail;
        var page = Pages[^1];
        page[Tail++] = (char)value.Length;
        value.CopyTo(page.AsSpan(Tail));
        Tail += value.Length;
        return pos;
    }

    public ReadOnlySpan<char> Get(int offset)
    {
        var page = Pages[offset >> 16];
        int start = offset & 65535;
        return page.AsSpan(start + 1, page[start]);
    }
}

public sealed class Snapshot
{
    internal const int Block = 8192;
    internal readonly List<FileRow[]> Pages = [];
    internal readonly NamePool Names = new();
    internal int[] Order = [];
    private BitArray _aliases = new(0);
    public ScanInfo Info { get; internal set; }
    public int Count { get; internal set; }
    public List<Folder> Folders { get; } = [new(-1, "")];
    public List<Gap> Gaps { get; } = [];
    public Folder Root => Folders[0];

    internal Snapshot(ScanInfo info) => Info = info;
    public ref readonly FileRow File(int i) => ref Pages[i / Block][i % Block];
    internal ref FileRow Mutable(int i) => ref Pages[i / Block][i % Block];
    public bool Alias(int i) => _aliases[i];
    public ReadOnlySpan<char> NameSpan(int i) => Names.Get(File(i).NameOffset);
    public string Name(int i) => NameSpan(i).ToString();
    public string FilePath(int i) => Format.PathOf(FolderPath(File(i).Parent), Name(i));

    public string FolderPath(int index)
    {
        if (index == 0) return "";
        var parts = new Stack<string>();
        while (index > 0)
        {
            var node = Folders[index];
            parts.Push(node.Name);
            index = node.Parent;
        }
        return string.Join('\\', parts);
    }

    public int FindFolder(string path)
    {
        int index = 0;
        if (path == "") return index;
        foreach (var part in path.Split('\\'))
        {
            index = Folders[index].Children?.FindIndexByName(this, part) ?? -1;
            if (index < 0) return -1;
        }
        return index;
    }

    public int FindFile(string path)
    {
        int folder = FindFolder(Format.Parent(path));
        if (folder < 0) return -1;
        var name = Format.Leaf(path);
        var f = Folders[folder];
        for (int i = f.First; i < f.First + f.Count; i++)
            if (NameSpan(i).SequenceEqual(name)) return i;
        return -1;
    }

    public IEnumerable<int> PathsFor(FileKey key)
    {
        if (key == default) yield break;
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            int m = lo + (hi - lo) / 2;
            if (File(Order[m]).Key.CompareTo(key) < 0) lo = m + 1; else hi = m;
        }
        while (lo < Count && File(Order[lo]).Key == key) yield return Order[lo++];
    }

    internal int AddFolder(int parent, string name)
    {
        int id = Folders.Count;
        (Folders[parent].Children ??= []).Add(id);
        Folders.Add(new Folder(parent, name));
        return id;
    }

    internal int Add(int parent, ReadOnlySpan<char> name, FileRow row)
    {
        if (Count % Block == 0) Pages.Add(new FileRow[Block]);
        var f = Folders[parent];
        if (f.Count == 0) f.First = Count;
        else if (f.First + f.Count != Count) throw new InvalidDataException("目录的文件必须连续写入");
        f.Count++;
        row.Parent = parent;
        row.NameOffset = Names.Add(name);
        Mutable(Count) = row;
        return Count++;
    }

    internal void AddGap(int parent, Gap gap)
    {
        Folders[parent].Gaps++;
        Gaps.Add(gap);
    }

    // A single path is credited in the occupancy tree. Comparison separately
    // prefers a common path, so adding an alias never bills the same file twice.
    internal void Seal(CancellationToken ct, Func<int, FileRow?>? retry = null)
    {
        var keys = new FileKey[Count];
        Order = new int[Count];
        for (int i = 0; i < Count; i++)
        {
            keys[i] = File(i).Key;
            Order[i] = i;
        }
        ct.ThrowIfCancellationRequested();
        Array.Sort(keys, Order);
        _aliases = new BitArray(Count);
        for (int begin = 0; begin < Count;)
        {
            if ((begin & 4095) == 0) ct.ThrowIfCancellationRequested();
            int end = begin + 1;
            if (keys[begin] != default)
                while (end < Count && keys[end] == keys[begin]) end++;
            if (end - begin > 1)
            {
                Array.Sort(Order, begin, end - begin, Comparer<int>.Create((l, r) => string.CompareOrdinal(FilePath(l), FilePath(r))));
                bool conflict = Conflict(begin, end);
                if (conflict && retry != null)
                {
                    bool allRead = true;
                    for (int j = begin; j < end; j++)
                    {
                        int i = Order[j];
                        var read = retry(i);
                        if (read is not { } value || value.Key != File(i).Key) { allRead = false; continue; }
                        value.Parent = File(i).Parent;
                        value.NameOffset = File(i).NameOffset;
                        Mutable(i) = value;
                    }
                    conflict = !allRead || Conflict(begin, end);
                }
                for (int j = begin; j < end; j++)
                {
                    int i = Order[j];
                    _aliases[i] = j != begin;
                    if (!conflict) continue;
                    Mutable(i).Size = -1;
                    AddGap(File(i).Parent, new Gap(FilePath(i), false, "同一对象的多次读数不一致"));
                }
            }
            begin = end;
        }
        Aggregate(ct);
    }

    private bool Conflict(int begin, int end)
    {
        ref readonly var first = ref File(Order[begin]);
        for (int j = begin + 1; j < end; j++)
        {
            ref readonly var next = ref File(Order[j]);
            if (first.Created != next.Created || first.Size != next.Size || first.Logical != next.Logical) return true;
        }
        return false;
    }

    private void Aggregate(CancellationToken ct)
    {
        for (int i = 0; i < Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (Alias(i)) continue;
            ref readonly var file = ref File(i);
            var folder = Folders[file.Parent];
            if (file.Size < 0 || file.Key == default) folder.Missing++;
            else folder.Allocated += file.Size;
            if (file.Logical >= 0) folder.Logical += file.Logical;
            folder.Objects++;
        }
        for (int i = Folders.Count - 1; i > 0; i--)
        {
            var f = Folders[i];
            var p = Folders[f.Parent];
            p.Allocated += f.Allocated;
            p.Logical += f.Logical;
            p.Missing += f.Missing;
            p.Objects += f.Objects;
            p.Gaps += f.Gaps;
        }
        Info = Info with
        {
            Allocated = Root.Allocated, FileCount = Root.Objects, FolderCount = Folders.Count,
            EntryCount = Count, GapCount = Gaps.Count,
            State = Info.Published && Gaps.Count > 0 ? "partial" : Info.State
        };
    }

    internal void LoadOrder(int[] order, CancellationToken ct)
    {
        Order = order;
        _aliases = new BitArray(Count);
        var seen = new BitArray(Count);
        for (int j = 0; j < Count; j++)
        {
            int i = Order[j];
            if (i < 0 || i >= Count || seen[i]) throw new InvalidDataException();
            seen[i] = true;
            _aliases[i] = j > 0 && File(i).Key != default && File(i).Key == File(Order[j - 1]).Key;
            if (j > 0 && File(i).Key.CompareTo(File(Order[j - 1]).Key) < 0) throw new InvalidDataException();
        }
        var header = Info;
        Aggregate(ct);
        if (Info != header) throw new InvalidDataException("历史统计与索引不符");
    }
}

internal static class FolderSearch
{
    public static int FindIndexByName(this List<int> children, Snapshot snapshot, string name)
    {
        foreach (var i in children)
            if (snapshot.Folders[i].Name == name) return i;
        return -1;
    }
}
