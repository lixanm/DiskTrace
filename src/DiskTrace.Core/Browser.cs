namespace DiskTrace.Core;

public enum BrowserSort { Allocated, Logical, Name, Recent }
public enum EntryKind { File, Folder, Gap }
public readonly record struct Node(EntryKind Kind, int Index)
{
    public bool Directory => Kind == EntryKind.Folder;
    public static Node Folder(int index) => new(EntryKind.Folder, index);
    public static Node File(int index) => new(EntryKind.File, index);
    public static Node Gap(int index) => new(EntryKind.Gap, index);
    public string Path(Snapshot s) => Kind switch
    {
        EntryKind.Folder => s.FolderPath(Index), EntryKind.File => s.FilePath(Index), _ => s.Gaps[Index].Path
    };
    public string Name(Snapshot s) => Kind switch
    {
        EntryKind.Folder => s.Folders[Index].Name, EntryKind.File => s.Name(Index), _ => Format.Leaf(s.Gaps[Index].Path)
    };
    public long? Size(Snapshot s) => Kind switch
    {
        EntryKind.Folder => Unread(s) ? null : s.Folders[Index].Allocated, EntryKind.File => s.File(Index).Allocated, _ => null
    };
    public long? Credited(Snapshot s) => IsAlias(s) ? 0 : Size(s);
    public long? Logical(Snapshot s) => Kind switch
    {
        EntryKind.Folder => Unread(s) ? null : s.Folders[Index].Logical, EntryKind.File => s.File(Index).Length, _ => null
    };
    public long Written(Snapshot s) => Kind switch
    {
        EntryKind.Folder => s.Folders[Index].Written, EntryKind.File => s.File(Index).Written, _ => 0
    };
    public long Created(Snapshot s) => Kind switch
    {
        EntryKind.Folder => s.Folders[Index].Created, EntryKind.File => s.File(Index).Created, _ => 0
    };
    public FileKey Key(Snapshot s) => Kind switch
    {
        EntryKind.Folder => s.Folders[Index].Key, EntryKind.File => s.File(Index).Key, _ => default
    };
    public bool IsAlias(Snapshot s) => Kind == EntryKind.File && s.Alias(Index);
    private bool Unread(Snapshot s) => s.Folders[Index] is { Gaps: > 0 } f && f.Objects == f.Missing;
}

public sealed record BrowserQuery(int Parent = 0, string Search = "", bool Recent = false,
    BrowserSort Sort = BrowserSort.Allocated, bool Reverse = false)
{
    public bool Global => Recent || Search.Length != 0;

    public List<Node> Run(Snapshot s, CancellationToken ct = default)
    {
        var result = new List<Node>();
        bool Matches(ReadOnlySpan<char> name) => Search == "" || name.Contains(Search, StringComparison.OrdinalIgnoreCase);
        if (!Global)
        {
            var parent = s.Folders[Parent];
            if (parent.Children != null)
                foreach (int i in parent.Children) result.Add(Node.Folder(i));
            for (int i = parent.First; i < parent.First + parent.Count; i++) result.Add(Node.File(i));
        }
        else
        {
            if (!Recent)
            {
                for (int i = 1; i < s.Folders.Count; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    if (Matches(s.Folders[i].Name)) result.Add(Node.Folder(i));
                }
            }
            long end = s.Info.End.ToFileTime(), start = end - TimeSpan.FromHours(168).Ticks;
            for (int i = 0; i < s.Count; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                if (Recent && (s.File(i).Written < start || s.File(i).Written > end || s.Alias(i))) continue;
                if (Matches(s.NameSpan(i))) result.Add(Node.File(i));
            }
        }
        if (!Recent)
        {
            var folder = Global ? null : s.FolderPath(Parent);
            for (int i = 0; i < s.Gaps.Count; i++)
            {
                var gap = s.Gaps[i];
                if (!gap.Excluded || folder != null && Format.Parent(gap.Path) != folder) continue;
                if (Matches(Format.Leaf(gap.Path))) result.Add(Node.Gap(i));
            }
        }
        SortItems(s, result, ct);
        return result;
    }

    public void SortItems(Snapshot s, List<Node> result, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlySpan<char> Name(Node n) => n.Kind == EntryKind.File ? s.NameSpan(n.Index) : n.Name(s).AsSpan();
        int Compare(Node a, Node b)
        {
            int cmp = Sort switch
            {
                BrowserSort.Allocated => Nullable.Compare(b.Credited(s), a.Credited(s)),
                BrowserSort.Logical => Nullable.Compare(b.Logical(s), a.Logical(s)),
                BrowserSort.Recent => b.Written(s).CompareTo(a.Written(s)),
                _ => 0
            };
            if (cmp == 0) cmp = Name(a).CompareTo(Name(b), StringComparison.OrdinalIgnoreCase);
            if (cmp == 0) cmp = a.Index.CompareTo(b.Index);
            return Reverse ? -cmp : cmp;
        }
        result.Sort(Compare);
        ct.ThrowIfCancellationRequested();
    }
}
