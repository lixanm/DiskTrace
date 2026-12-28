namespace DiskTrace.Core;

// A bounded index for painting, separate from the complete, scrollable
// directory catalog. A child's bytes are never added to a parent's bytes again.
public sealed record MapLevel(int Folder, long Total, int Positive, List<Node> Largest,
    long FolderBytes, int FolderCount, List<Node> Directories);
public enum MapItems { Any, Folders, Files }
public sealed record MapRemainder(int Parent, HashSet<Node> Displayed, MapItems Kind = MapItems.Any)
{
    public List<Node> Read(Snapshot s, CancellationToken ct)
    {
        var nodes = new BrowserQuery(Parent).Run(s, ct);
        nodes.RemoveAll(n => !(n.Credited(s) > 0) || Displayed.Contains(n)
            || Kind == MapItems.Folders && !n.Directory || Kind == MapItems.Files && n.Directory);
        return nodes;
    }
}

public sealed class SpaceView
{
    public const int MaxDepth = 6;
    const int Retain = 96;
    public int Parent { get; }
    public List<Node> Folders { get; } = [];
    public Dictionary<int, MapLevel> Levels { get; } = [];
    private SpaceView(int parent) => Parent = parent;

    public static SpaceView Build(Snapshot s, int parent, List<Node> ranked, CancellationToken ct = default)
    {
        var result = new SpaceView(parent);
        var root = s.Folders[parent];
        string scope = s.FolderPath(parent);
        // Directory entries which were skipped before opening (e.g. junctions)
        // still belong in the folder list, with an explicit unknown size.
        var missing = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < s.Gaps.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            var g = s.Gaps[i];
            if (g.Directory && g.Path != scope && Format.Under(g.Path, scope)) missing.TryAdd(g.Path, i);
        }
        var stack = new Stack<int>();
        stack.Push(parent);
        while (stack.TryPop(out int f))
        {
            if ((result.Folders.Count & 2047) == 0) ct.ThrowIfCancellationRequested();
            if (f != parent)
            {
                result.Folders.Add(Node.Folder(f));
                if (missing.Count != 0 && s.Folders[f].Gaps != 0) missing.Remove(s.FolderPath(f));
            }
            if (s.Folders[f].Children is { } children)
                foreach (int c in children) stack.Push(c);
        }
        foreach (int i in missing.Values) result.Folders.Add(Node.Gap(i));
        new BrowserQuery().SortItems(s, result.Folders, ct);

        int positive = 0, folderCount = 0;
        long folderBytes = 0;
        var dirs = new List<Node>();
        foreach (var node in ranked)
        {
            if ((positive & 4095) == 0) ct.ThrowIfCancellationRequested();
            long? amount = node.Credited(s);
            if (!(amount > 0)) break;
            if (node.Directory)
            {
                if (dirs.Count < Retain) dirs.Add(node);
                folderBytes += amount.Value;
                folderCount++;
            }
            positive++;
        }
        var level = new MapLevel(parent, root.Allocated, positive, ranked.GetRange(0, Math.Min(positive, Retain)),
            folderBytes, folderCount, dirs);
        result.Levels.Add(parent, level);
        void Fill(MapLevel p, int depth)
        {
            if (depth >= MaxDepth) return;
            foreach (var node in p.Directories)
            {
                ct.ThrowIfCancellationRequested();
                // Finer levels are generated when the user zooms to a smaller region.
                if ((double)s.Folders[node.Index].Allocated * 1500 < root.Allocated) continue;
                var child = Collect(s, node.Index, ct);
                result.Levels.Add(node.Index, child);
                Fill(child, depth + 1);
            }
        }
        Fill(level, 1);
        return result;
    }

    // Only buffered candidates for a visible branch are sorted. A million tiny
    // files need no per-file UI objects or per-file path strings.
    private static MapLevel Collect(Snapshot s, int parent, CancellationToken ct)
    {
        var folder = s.Folders[parent];
        int positive = 0;
        long folderBytes = 0;
        var queue = new PriorityQueue<Node, (long bytes, int order)>();
        void Candidate(Node n)
        {
            var bytes = n.Credited(s);
            if (!(bytes > 0)) return;
            if (n.Directory) folderBytes += bytes.Value;
            positive++;
            if (queue.Count == Retain)
            {
                queue.TryPeek(out _, out var least);
                if (bytes.Value <= least.bytes) return;
                queue.Dequeue();
            }
            queue.Enqueue(n, (bytes.Value, -positive));
        }
        if (folder.Children != null)
            foreach (int i in folder.Children)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                Candidate(Node.Folder(i));
            }
        // Save a separate directory ranking before adding files to the same heap.
        // Even thousands of large files cannot eject folders from this list.
        int folderCount = positive;
        var dirs = queue.UnorderedItems.Select(x => x.Element).ToList();
        new BrowserQuery().SortItems(s, dirs, ct);
        for (int i = folder.First; i < folder.First + folder.Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            Candidate(Node.File(i));
        }
        var nodes = folderCount == positive ? dirs : queue.UnorderedItems.Select(x => x.Element).ToList();
        if (nodes != dirs) new BrowserQuery().SortItems(s, nodes, ct);
        return new MapLevel(parent, folder.Allocated, positive, nodes, folderBytes, folderCount, dirs);
    }

    public List<Node> FilterFolders(Snapshot s, string input, BrowserSort sort, bool reverse, CancellationToken ct = default)
    {
        if (input.Length == 0 && sort == BrowserSort.Allocated && !reverse) return Folders;
        bool path = input.Contains('\\') || input.Contains('/') || input.Contains(':');
        string term = input.Replace('/', '\\');
        var result = new List<Node>();
        for (int i = 0; i < Folders.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            var node = Folders[i];
            if (term.Length == 0 || (path ? s.Info.Volume.Root + node.Path(s) : node.Name(s))
                .Contains(term, StringComparison.OrdinalIgnoreCase)) result.Add(node);
        }
        if (sort != BrowserSort.Allocated || reverse)
            new BrowserQuery(Sort: sort, Reverse: reverse).SortItems(s, result, ct);
        return result;
    }
}
