namespace DiskTrace;

// A binary partition survives across scans. Interpolating the shares of the
// leaves (rather than their corners) keeps every intermediate frame tiled,
// including changes of rank and arrivals/departures.
internal sealed class ReplayLayout
{
    internal readonly record struct Id(EntryKind Kind, FileKey File, long Created, string Fallback)
    {
        internal static Id Of(Snapshot s, Node? node)
        {
            if (node is not { } n) return new(EntryKind.Gap, default, 0, "other");
            var key = n.Key(s);
            long created = n.Created(s);
            return key != default && created > 0 ? new(n.Kind, key, created, "")
                : new(n.Kind, default, 0, n.Path(s));
        }
    }

    internal sealed class Cell(Id id, SpaceMap.Tile tile)
    {
        internal Id Key { get; } = id;
        internal SpaceMap.Tile Tile = tile;
        internal double Start, Target, Share, StartOpacity, Opacity;
        internal Rect Bounds;
    }

    sealed class Cut
    {
        internal Cell? Leaf;
        internal Cut? Left, Right;
        internal bool Across;
        internal double Weight;

        internal Cut(Cell cell) { Leaf = cell; Weight = cell.Target; }
        internal Cut(Cut left, Cut right, bool across)
        {
            Left = left; Right = right; Across = across;
            Weight = left.Weight + right.Weight;
        }

        internal static Cut Build(List<Cell> cells, int offset, int count, Rect rect)
        {
            if (count == 1) return new Cut(cells[offset]);
            double sum = 0;
            for (int i = 0; i < count; i++) sum += cells[offset + i].Target;
            int n = 1;
            double left = cells[offset].Target;
            while (n < count - 1 && Math.Abs(left + cells[offset + n].Target - sum / 2) < Math.Abs(left - sum / 2))
                left += cells[offset + n++].Target;
            bool across = rect.Width >= rect.Height;
            var (first, second) = Split(rect, left / sum, across);
            return new(Build(cells, offset, n, first), Build(cells, offset + n, count - n, second), across);
        }

        internal (Rect first, Rect second) Divide(Rect rect)
        {
            double part = Weight > 0 ? Math.Clamp(Left!.Weight / Weight, 0, 1) : 0;
            return Split(rect, part, Across);
        }

        static (Rect first, Rect second) Split(Rect rect, double part, bool across)
        {
            if (across)
            {
                double w = rect.Width * part;
                return (new(rect.X, rect.Y, w, rect.Height), new(rect.X + w, rect.Y, rect.Width - w, rect.Height));
            }
            double h = rect.Height * part;
            return (new(rect.X, rect.Y, rect.Width, h), new(rect.X, rect.Y + h, rect.Width, rect.Height - h));
        }

        internal double Sum(bool target)
        {
            if (Leaf is { } c) return Weight = target ? c.Target : c.Share;
            return Weight = Left!.Sum(target) + Right!.Sum(target);
        }

        internal void Arrange(Rect rect)
        {
            if (Leaf is { } c) { c.Bounds = rect; return; }
            var (first, second) = Divide(rect);
            Left!.Arrange(first);
            Right!.Arrange(second);
        }

        internal Cut Insert(Cut added, Rect rect)
        {
            if (Leaf != null || added.Weight >= Weight * .48)
                return new(this, added, rect.Width >= rect.Height);
            var (left, right) = Divide(rect);
            if (Left!.Weight >= Right!.Weight) Left = Left.Insert(added, left);
            else Right = Right.Insert(added, right);
            Weight = Left.Weight + Right.Weight;
            return this;
        }

        internal Cut? Prune()
        {
            if (Leaf != null) return Leaf.Share > 0 ? this : null;
            Left = Left!.Prune();
            Right = Right!.Prune();
            return Left == null ? Right : Right == null ? Left : this;
        }
    }

    readonly Dictionary<Id, Cell> _cells = [];
    Cut? _tree;
    internal IEnumerable<Cell> Cells => _cells.Values;
    internal int Count => _cells.Count;

    internal void Set(IReadOnlyList<(Id Key, SpaceMap.Tile Tile)> frame, Rect bounds)
    {
        // A seek can interrupt an unfinished transition. Start precisely at
        // the last rendered proportions, never at the original destination.
        Prune();
        foreach (var c in _cells.Values)
        {
            c.Start = c.Share;
            c.StartOpacity = c.Opacity;
            c.Target = 0;
        }
        long total = frame.Sum(x => x.Tile.Size);
        var entering = new List<Cell>();
        foreach (var (key, tile) in frame)
        {
            if (!_cells.TryGetValue(key, out var cell))
            {
                cell = new(key, tile);
                _cells.Add(key, cell);
                entering.Add(cell);
            }
            cell.Tile = tile;
            cell.Target = total > 0 ? tile.Size / (double)total : 1;
        }
        if (_tree == null && entering.Count != 0)
        {
            _tree = Cut.Build(entering, 0, entering.Count, bounds);
            return;
        }
        _tree?.Sum(true);
        foreach (var cell in entering.OrderByDescending(x => x.Target))
        {
            var leaf = new Cut(cell);
            _tree = _tree?.Insert(leaf, bounds) ?? leaf;
        }
    }

    internal void Seek(double t, Rect bounds)
    {
        // Smoothstep has zero speed at both endpoints.
        double p = t * t * (3 - 2 * t);
        foreach (var c in _cells.Values)
        {
            c.Share = c.Start * (1 - p) + c.Target * p;
            c.Opacity = c.StartOpacity * (1 - p) + (c.Target > 0 ? p : 0);
        }
        _tree?.Sum(false);
        _tree?.Arrange(bounds);
    }

    internal void Prune()
    {
        _tree = _tree?.Prune();
        foreach (var (id, cell) in _cells)
            if (cell.Share == 0)
            {
                cell.Target = 0;
                _cells.Remove(id);
            }
    }
}
