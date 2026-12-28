using System.Windows.Media.Animation;

namespace DiskTrace;

// The replay map owns at most two sets of visible tiles, never snapshots or
// the full file index. Buttons and text for surviving objects are reused.
internal sealed class SpaceMap : Canvas
{
    static readonly string[] Colors = ["#4169D3", "#087E86", "#7655B5", "#427DAF", "#9E5D36",
        "#41758A", "#8463B0", "#377E65", "#77609F", "#586FA6", "#A45172", "#597595"];
    internal sealed record Tile(Node? Item, string Name, long Size, string Fill, int Start = 0, int Members = 0,
        string Change = "", ExplorerTarget? Location = null);
    internal static string ColorAt(int rank) => Colors[rank % Colors.Length];

    internal static readonly TimeSpan Transition = TimeSpan.FromMilliseconds(1050);
    static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(SpaceMap), new PropertyMetadata(1d,
            (owner, e) => ((SpaceMap)owner).Paint((double)e.NewValue)));
    readonly Dictionary<ReplayLayout.Cell, TileButton> _buttons = [];
    readonly ReplayLayout _layout = new();
    readonly Action<Tile> _activate;
    readonly TileMenu? _menu;
    Guid? _frame;
    bool _binding;
    internal double Progress { get; private set; } = 1;
    internal IEnumerable<ReplayLayout.Cell> Cells => _layout.Cells;
    Rect CanvasBounds => new(0, 0, ActualWidth > 0 ? ActualWidth : 420, ActualHeight > 0 ? ActualHeight : Height);

    internal SpaceMap(Action<Tile> activate, TileMenu? menu = null)
    {
        _activate = activate;
        _menu = menu;
        ClipToBounds = true;
        UseLayoutRounding = false;
        Height = 174;
        SizeChanged += (_, _) => Paint(Progress);
        this.As("占用回放，图块按已统计的分配量缩放，数字为所选记录的实测值", "Treemap");
    }

    // Items are already ranked by credited bytes off the UI thread. A resize
    // needs only the first tiles, the positive prefix length and the parent sum.
    internal static List<Tile> Tiles(Snapshot data, List<Node> items, long total, double area, bool stable)
    {
        if (total <= 0) return [];
        int positive = 0, end = items.Count;
        while (positive < end)
        {
            int mid = positive + (end - positive) / 2;
            if (items[mid].Credited(data) > 0) positive = mid + 1;
            else end = mid;
        }
        int limit = stable ? 14 : 30;
        int count = 0;
        while (count < positive && count < limit && (count == 0 || items[count].Credited(data)!.Value * area / total >= 450)) count++;
        var tiles = new List<Tile>();
        for (int i = 0; i < count; i++)
        {
            var node = items[i];
            var name = node.Name(data);
            if (node.Directory && data.Info.Demo) name = DemoData.Label(data.Info, node.Path(data));
            tiles.Add(new(node, name, node.Credited(data)!.Value, ColorAt(i)));
        }
        if (count < positive)
        {
            int members = positive - count;
            tiles.Add(new(null, $"其他 {members:N0} 项", total - tiles.Sum(t => t.Size), "#64748D", count, members));
        }
        return tiles;
    }

    internal void Show(Snapshot s, List<Node> items, Report? comparison, bool animate)
    {
        // Fix the cutoff for a whole run so window resizing does not itself
        // cause folders to enter or leave the "other" group.
        var tiles = Tiles(s, items, s.Root.Allocated, 420 * 174, true);
        var frame = new List<(ReplayLayout.Id, Tile)>();
        foreach (var tile in tiles)
        {
            var key = ReplayLayout.Id.Of(s, tile.Item);
            var change = CaptionChange(s, tile, comparison);
            var location = ExplorerTarget.From(s, tile.Item ?? Node.Folder(0));
            frame.Add((key, tile with { Change = change, Location = location }));
        }
        if (frame.Count == 0)
            frame.Add((new(EntryKind.Gap, default, 0, "empty"), new(null, "本层没有可绘制的已分配空间", 0, "#64748D")));
        AnimateTo(s.Info.Id, frame, animate && SystemParameters.ClientAreaAnimation);
    }

    static string CaptionChange(Snapshot s, Tile tile, Report? report)
    {
        if (report == null || tile.Item is not { } n) return "";
        var a = report.A;
        if (n.Directory)
        {
            string path = n.Path(s);
            int i = a.FindFolder(path);
            var key = ReplayLayout.Id.Of(s, n);
            // A root folder can have a new name while it keeps the same
            // identity. Use the same identity for its label and its motion.
            if (key.File != default && (i < 0 || ReplayLayout.Id.Of(a, Node.Folder(i)) != key))
            {
                int prior = a.Root.Children?.Find(index => a.Folders[index].Key == key.File &&
                    a.Folders[index].Created == key.Created) ?? 0;
                if (prior > 0) i = prior;
            }
            if (i < 0) return a.Gaps.Any(g => Format.Under(path, g.Path)) ? "" : "本层新增";
            if (!Node.Folder(i).Size(a).HasValue) return "";
            if (ReplayLayout.Id.Of(a, Node.Folder(i)) != key) return "";
            long delta = tile.Size - a.Folders[i].Allocated;
            return delta == 0 ? "" : Delta(delta);
        }
        foreach (var c in report.Groups.FirstOrDefault(g => g.Path == "")?.Changes ?? [])
        {
            if (c.New != n.Index) continue;
            if (c.Kind == EventKind.Appear) return "新增";
            return c.Delta is null or 0 ? "" : Delta(c.Delta);
        }
        return "";
    }

    internal void AnimateTo(Guid id, IReadOnlyList<(ReplayLayout.Id Key, Tile Tile)> frame, bool motion)
    {
        bool move = motion && _frame.HasValue && id != _frame;
        _frame = id;
        _binding = true;
        BeginAnimation(ProgressProperty, null);
        _layout.Set(frame, CanvasBounds);
        foreach (var cell in _layout.Cells)
        {
            if (!_buttons.TryGetValue(cell, out var visual))
            {
                var tile = cell.Tile;
                if (tile.Item != null)
                {
                    var used = _buttons.Values.Select(x => x.Fill);
                    var color = Colors.Except(used).FirstOrDefault() ?? tile.Fill;
                    cell.Tile = tile with { Fill = color };
                }
                visual = _buttons[cell] = new(cell, _activate);
                _menu?.Attach(visual.Button, () =>
                {
                    var item = cell.Tile;
                    if (cell.Target <= 0 || item.Size == 0 || item.Location == null) return null;
                    return new(item.Location, item.Item == null,
                        item.Item == null ? "查看清单" : "查看占用", () => _activate(item));
                });
                Children.Add(visual.Button);
            }
            visual.Update(move);
        }
        _binding = false;
        Paint(move ? 0 : 1);
        if (move)
        {
            var animation = new DoubleAnimation(0, 1, Transition) { FillBehavior = FillBehavior.Stop };
            BeginAnimation(ProgressProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }
    }

    internal void Paint(double progress)
    {
        if (_binding) return;
        Progress = Math.Clamp(progress, 0, 1);
        _layout.Seek(Progress, CanvasBounds);
        foreach (var cell in _layout.Cells) _buttons[cell].Place(Progress);
        if (Progress >= 1) _layout.Prune();
        foreach (var (cell, visual) in _buttons)
        {
            if (cell.Share > 0 || cell.Target > 0) continue;
            Children.Remove(visual.Button);
            _buttons.Remove(cell);
        }
    }

    sealed class TileButton
    {
        readonly ReplayLayout.Cell _cell;
        readonly TextBlock _name = T("", 13, White, true);
        readonly TextBlock _before = T("", 12, White);
        readonly TextBlock _amount = T("", 12, White);
        readonly TextBlock _change = T("", 12, White, true);
        readonly Border _pulse = new() { Background = C(White), IsHitTestVisible = false };
        bool _changed;
        internal Button Button { get; }
        internal string Fill { get; }

        internal TileButton(ReplayLayout.Cell cell, Action<Tile> activate)
        {
            _cell = cell;
            Fill = cell.Tile.Fill;
            var numbers = new Grid { Children = { _before, _amount } };
            var label = V(_name, numbers.At(top: 2), _change.At(top: 5)).At(7, 6, 5);
            var content = new Grid { Children = { label, _pulse }, ClipToBounds = true };
            Button = Click(content, () => { if (_cell.Target > 0) activate(_cell.Tile); }, "", Fill, 0, 0, true);
            Button.VerticalContentAlignment = VerticalAlignment.Stretch;
            Button.ClipToBounds = true;
        }

        internal void Update(bool move)
        {
            var t = _cell.Tile;
            bool enabled = _cell.Target > 0 && t.Size > 0;
            Button.IsHitTestVisible = Button.Focusable = enabled;
            if (_cell.Target <= 0) return;
            _name.Text = t.Name;
            _before.Text = _amount.Text;
            _amount.Text = t.Size == 0 ? "" : Size(t.Size);
            _change.Text = t.Change;
            _changed = move && _before.Text.Length != 0 && _before.Text != _amount.Text;
            string note = t.Change.Length > 0 ? "\n已统计占用较起点  " + t.Change : "";
            string tip = t.Name + (t.Size > 0 ? "\n" + Size(t.Size) + "  ·  " + Bytes(t.Size) : "") + note;
            Button.As(tip).Tip(tip);
        }

        internal void Place(double progress)
        {
            Rect rect = _cell.Bounds;
            double w = Math.Max(0, rect.Width - 3), h = Math.Max(0, rect.Height - 3);
            SetLeft(Button, rect.X + 1.5);
            SetTop(Button, rect.Y + 1.5);
            Button.Width = w; Button.Height = h;
            Button.Opacity = _cell.Opacity;
            static double Fade(double x) => Math.Clamp(x / 10, 0, 1);
            _name.Opacity = Fade(Math.Min(w - 18, h - 19));
            double room = Fade(Math.Min(w - 34, h - 35));
            double blend = _changed ? Math.Clamp((progress - .18) / .60, 0, 1) : 1;
            // Keep a reading visible while values change. Limit the overlap
            // to a short dissolve so the two labels don't blur for long.
            _before.Opacity = room * Math.Clamp((.62 - blend) / .44, 0, 1);
            _amount.Opacity = room * Math.Clamp((blend - .38) / .44, 0, 1);
            _change.Opacity = Fade(Math.Min(w - 56, h - 59)) * blend;
            _pulse.Opacity = _changed ? .16 * Math.Sin(progress * Math.PI) : 0;
        }
    }

}
