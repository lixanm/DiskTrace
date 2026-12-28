using K = System.Windows.Input.Key;

namespace DiskTrace;

// Full-size, zoomable directory map. Parent captions use the top of a tile.
// Within the remaining interior each sibling's area equals its byte share.
internal sealed class NestedMap : Canvas
{
    internal sealed record Palette(string Header, string Secondary, string Pale, string Ink, string Stroke);
    static readonly Palette[] Colors =
    [
        new("#345EC2","#577DCE","#E4EEFF","#163C83","#B6CEF5"),
        new("#08796F","#269288","#DCF5F0","#075E53","#A4DCD4"),
        new("#6847AD","#8567BF","#F0E9FC","#563297","#CFBDF0"),
        new("#226D94","#4D8AAD","#DFEFF9","#194F73","#B2D3EA"),
        new("#9C5719","#B47030","#FFF0D9","#794016","#F0CF9D"),
        new("#4F7386","#6B8E9F","#E5EFF6","#244E64","#BFD6E4"),
        new("#9B4561","#B36C82","#FBE7EF","#812B4A","#EBBBD0"),
        new("#426E39","#608D57","#E7F3DF","#385D2E","#C4DEB9")
    ];
    static readonly Palette More = new("#53677E","#667F99","#EDF2F8","#43556F","#CCD8EA");
    internal sealed record Block(Node? Node, long Bytes, int OtherCount = 0, MapItems Kind = MapItems.Any);
    readonly SpaceView _view;
    readonly Snapshot _s;
    readonly int _depth;
    readonly bool _binary, _preferFolders;
    readonly Action<Node> _select, _enter;
    readonly Action<MapRemainder> _other;
    readonly TileMenu? _menu;
    readonly Dictionary<Node, Rect> _bounds = [];
    readonly Border _focus = new() { BorderBrush = C("#112C51"), CornerRadius = new CornerRadius(7),
        BorderThickness = new Thickness(2.5), IsHitTestVisible = false };
    Node? _selected;
    internal int VisibleCount => _bounds.Count;
    internal int RenderedDepth { get; private set; }

    internal NestedMap(Snapshot s, SpaceView view, Node? selected, int depth, bool binary, bool preferFolders, Action<Node> select,
        Action<Node> enter, Action<MapRemainder> other, TileMenu? menu = null)
    {
        _s = s; _view = view; _selected = selected; _depth = depth; _binary = binary;
        _preferFolders = preferFolders;
        _select = select; _enter = enter; _other = other;
        _menu = menu;
        ClipToBounds = true;
        SizeChanged += (_, _) => Redraw();
        this.As("多层占用图。单击选中，双击或按 Enter 放大文件夹，右键复制路径或在资源管理器中打开。", "Treemap");
    }

    internal static Palette ColorFor(int order) => Colors[order % Colors.Length];

    internal void Select(Node? item)
    {
        _selected = item;
        _focus.Visibility = Visibility.Collapsed;
        if (item is not { } node || node.Kind == EntryKind.Gap) return;
        bool exact = true;
        while (!_bounds.TryGetValue(node, out _))
        {
            int parent = node.Directory ? _s.Folders[node.Index].Parent : _s.File(node.Index).Parent;
            if (parent < 0 || parent == _view.Parent) return;
            node = Node.Folder(parent);
            exact = false;
        }
        var r = _bounds[node];
        if (r.Width < 5 || r.Height < 5) return;
        _focus.Width = r.Width;
        _focus.Height = r.Height;
        SetLeft(_focus, r.Left); SetTop(_focus, r.Top);
        _focus.BorderThickness = new Thickness(exact ? 3 : 1.5);
        _focus.Visibility = Visibility.Visible;
    }

    void Redraw()
    {
        Children.Clear();
        _bounds.Clear();
        RenderedDepth = 0;
        if (ActualWidth < 15 || ActualHeight < 15) return;
        var root = _view.Levels[_view.Parent];
        if (root.Positive == 0)
        {
            var label = Note(_s.Folders[root.Folder].Gaps > 0 ?
                "没有可以绘制的已分配空间。可查看文件夹清单中的未读项。" : "此层没有占用空间的项目。");
            label.TextAlignment = TextAlignment.Center;
            var empty = Box(label, Soft, 12, 9, Clear);
            empty.Width = ActualWidth; empty.Height = ActualHeight;
            Children.Add(empty);
            return;
        }
        RenderLevel(root, new Rect(0, 0, ActualWidth, ActualHeight), 1, null);
        Children.Add(_focus);
        Select(_selected);
    }

    internal static List<Block> Blocks(Snapshot s, MapLevel level, double area, int depth, bool preferFolders = false)
    {
        if (level.Total <= 0) return [];
        var blocks = new List<Block>();
        bool folders = preferFolders && level.FolderCount > 0;
        var ranked = folders ? level.Directories : level.Largest;
        int limit = ranked.Any(n => n.Directory) ? 96 : 30;
        double threshold = depth == 1 ? 1050 : 730;
        long shown = 0;
        foreach (var n in ranked)
        {
            long bytes = n.Credited(s) ?? 0;
            // A tiny first item can be thinner than its own border. When the
            // whole branch is that dense, keep every item in the same group.
            if (bytes <= 0 || blocks.Count == limit || bytes * area / level.Total < threshold) break;
            blocks.Add(new Block(n, bytes));
            shown += bytes;
        }
        int remaining = (folders ? level.FolderCount : level.Positive) - blocks.Count;
        // The last folder is more useful under its own name than as "other 1".
        if (remaining == 1 && blocks.Count < ranked.Count)
        {
            var last = ranked[blocks.Count];
            long bytes = last.Credited(s)!.Value;
            blocks.Add(new(last, bytes));
            shown += bytes;
            remaining = 0;
        }
        long rest = (folders ? level.FolderBytes : level.Total) - shown;
        if (remaining > 0 && rest > 0)
            blocks.Add(new Block(null, rest, remaining, folders ? MapItems.Folders : MapItems.Any));
        if (folders && level.Total > level.FolderBytes)
        {
            var files = new Block(null, level.Total - level.FolderBytes, level.Positive - level.FolderCount, MapItems.Files);
            int index = blocks.FindIndex(x => x.Bytes < files.Bytes);
            blocks.Insert(index < 0 ? blocks.Count : index, files);
        }
        return blocks;
    }

    // Squarified sibling layout. Fill a short-edge strip while adding the next
    // child would improve its worst aspect ratio, then recurse on the remainder.
    internal static void Place(List<Block> blocks, Rect rect, Action<Block, Rect> put)
    {
        long total = blocks.Sum(t => t.Bytes);
        int i = 0;
        while (i < blocks.Count && rect.Width > 0 && rect.Height > 0 && total > 0)
        {
            if (i == blocks.Count - 1) { put(blocks[i], rect); break; }
            if (blocks.Count - i <= 5)
            {
                PlaceTail(blocks, i, blocks.Count, total, rect, put);
                break;
            }
            bool columns = rect.Width >= rect.Height;
            double edge = columns ? rect.Height : rect.Width;
            double scale = rect.Width * rect.Height / total;
            double Ratio(double sum, double min, double max)
            {
                double square = sum * sum * scale / (edge * edge);
                return Math.Max(max / square, square / min);
            }
            long weight = blocks[i].Bytes, least = weight, most = weight;
            int end = i + 1;
            while (end < blocks.Count)
            {
                long next = blocks[end].Bytes;
                long low = Math.Min(least, next), high = Math.Max(most, next);
                if (Ratio(weight + next, low, high) > Ratio(weight, least, most)) break;
                weight += next;
                least = low; most = high;
                end++;
            }
            double strip = (columns ? rect.Width : rect.Height) * ((double)weight / total);
            double offset = 0;
            for (; i < end; i++)
            {
                double length = i + 1 == end ? Math.Max(0, edge - offset) : edge * ((double)blocks[i].Bytes / weight);
                var bounds = columns ? new Rect(rect.X, rect.Y + offset, strip, length)
                    : new Rect(rect.X + offset, rect.Y, length, strip);
                put(blocks[i], bounds);
                offset += length;
            }
            total -= weight;
            rect = columns ? new Rect(rect.X + strip, rect.Y, Math.Max(0, rect.Width - strip), rect.Height)
                : new Rect(rect.X, rect.Y + strip, rect.Width, Math.Max(0, rect.Height - strip));
        }
    }

    // A greedy last strip can leave the smallest folder only a few pixels wide.
    // Try both cut directions on the last <=5 siblings and prefer shapes that
    // can fit two lines or a long single line. Every cut is still byte-exact.
    static double PlaceTail(List<Block> blocks, int start, int end, long total, Rect area, Action<Block, Rect>? put)
    {
        if (end - start == 1)
        {
            put?.Invoke(blocks[start], area);
            double w = Math.Max(.001, area.Width), h = Math.Max(.001, area.Height);
            double stacked = Math.Max(52 / w, 36 / h);
            double inline = Math.Max(92 / w, 19 / h);
            double turned = Math.Max(20 / w, 95 / h);
            double fit = Math.Min(stacked, Math.Min(inline, turned));
            return Math.Max(w / h, h / w) + 40 * Math.Max(0, fit - 1);
        }
        double best = double.PositiveInfinity;
        int split = start + 1;
        long firstBytes = 0, running = 0;
        Rect first = default, second = default;
        for (int k = start + 1; k < end; k++)
        {
            running += blocks[k - 1].Bytes;
            for (int axis = 0; axis < 2; axis++)
            {
                bool columns = axis == 0;
                double w = area.Width, h = area.Height, x = area.X, y = area.Y;
                double cut = (columns ? w : h) * ((double)running / total);
                var a = columns ? new Rect(x, y, cut, h) : new Rect(x, y, w, cut);
                var b = columns ? new Rect(x + cut, y, w - cut, h) : new Rect(x, y + cut, w, h - cut);
                double cost = PlaceTail(blocks, start, k, running, a, null);
                if (cost >= best) continue;
                cost += PlaceTail(blocks, k, end, total - running, b, null);
                if (cost >= best) continue;
                best = cost;
                split = k; firstBytes = running; first = a; second = b;
            }
        }
        if (put != null)
        {
            PlaceTail(blocks, start, split, firstBytes, first, put);
            PlaceTail(blocks, split, end, total - firstBytes, second, put);
        }
        return best;
    }

    void RenderLevel(MapLevel level, Rect area, int depth, Palette? inherited)
    {
        var blocks = Blocks(_s, level, area.Width * area.Height, depth, _preferFolders);
        RenderedDepth = Math.Max(RenderedDepth, depth);
        int rank = 0;
        Place(blocks, area, (block, bounds) =>
        {
            var theme = block.Node.HasValue ? inherited ?? ColorFor(rank) : More;
            if (block.Node != null) rank++;
            double gap = depth == 1 ? 2.8 : 1.7;
            if (bounds.Width <= gap || bounds.Height <= gap) return;
            var box = new Rect(bounds.Left + gap / 2, bounds.Top + gap / 2, bounds.Width - gap, bounds.Height - gap);
            double w = box.Width, h = box.Height;
            bool folder = block.Node?.Directory == true;
            bool primary = depth == 1;
            string title = block.Node is { } node
                ? node.Directory ? DemoData.Label(_s.Info, node.Path(_s)) : node.Name(_s)
                : block.OtherCount == level.Positive && block.Kind == MapItems.Any
                ? $"共 {block.OtherCount:N0} 项" : block.Kind switch
                {
                    MapItems.Files => $"本层文件 {block.OtherCount:N0} 个",
                    MapItems.Folders => $"其他文件夹 {block.OtherCount:N0} 个",
                    _ => $"其他 {block.OtherCount:N0} 项"
                };
            string amount = Occupancy(block.Bytes, _binary);
            string fill = folder ? (depth % 2 == 1 ? theme.Header : theme.Secondary) : theme.Pale;
            string fg = folder ? White : theme.Ink;
            var child = folder && depth < _depth && w >= 64 && h >= 70
                ? _view.Levels.GetValueOrDefault(block.Node!.Value.Index) : null;
            bool canExpand = child is { Positive: > 0 } && (!_preferFolders || child.FolderCount > 0);
            var (text, pad, header) = TileCaption.Layout(title, amount, fg, w, h, primary, canExpand);
            bool expanded = header > 0;

            void Choose()
            {
                if (block.Node is { } n) _select(n);
                else _other(new MapRemainder(level.Folder,
                    blocks.Where(t => t.Node.HasValue).Select(t => t.Node!.Value).ToHashSet(), block.Kind));
            }
            var b = Click(text, Choose, title + " " + amount, fill, pad, 0, true);
            b.VerticalContentAlignment = expanded ? VerticalAlignment.Top : VerticalAlignment.Center;
            b.Width = w; b.Height = h; b.ClipToBounds = true;
            if (!folder) { b.BorderBrush = C(theme.Stroke); b.BorderThickness = new Thickness(1); }
            else if (!primary) { b.BorderBrush = C("#B8FFFFFF"); b.BorderThickness = new Thickness(1); }
            var path = block.Node?.Path(_s);
            string location = path == null ? "单击查看清单" : _s.Info.Volume.Root + path;
            _menu?.Attach(b, () =>
            {
                if (block.Node is not { } clicked)
                    return new(ExplorerTarget.From(_s, Node.Folder(level.Folder)), true, "查看清单", Choose);
                return new(ExplorerTarget.From(_s, clicked), false,
                    folder ? "进入文件夹" : "查看文件详情", () => _enter(clicked));
            });
            string numbers = Bytes(block.Bytes) + "    ·    本层 " + Portion(block.Bytes, level.Total);
            b.Tip(location + "\n" + amount + "   ·   " + numbers);
            // Create the richer tooltip only for the block under the pointer.
            // Keep the full path and unrounded count even for a hairline tile.
            ToolTipService.SetInitialShowDelay(b, w < 125 || h < 60 ? 135 : 320);
            b.ToolTipOpening += (_, _) =>
            {
                if (b.ToolTip is ToolTip) return;
                b.ToolTip = new ToolTip
                {
                    MaxWidth = 520, Background = C(CardColor), BorderBrush = C(Line), Padding = new Thickness(12, 8, 12, 10),
                    Content = V(T(title, 16, Ink, true, true), T(amount, 15, Accent, true).At(top: 3),
                        T(numbers, 12.5, Ink, false, true).At(top: 3), Note(location, Muted, 12.5).At(top: 4))
                };
            };
            if (block.Node is { } item)
            {
                _bounds[item] = box;
                b.As(title + " " + amount, "Tile:" + path);
                b.PreviewMouseDoubleClick += (_, e) =>
                {
                    if (e.ChangedButton != MouseButton.Left) return;
                    e.Handled = true;
                    _enter(item);
                };
                b.PreviewKeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; _enter(item); } };
            }
            else b.As(title + " " + amount, (block.Kind == MapItems.Files ? "Files:" : "Other:") + level.Folder);
            SetLeft(b, box.X); SetTop(b, box.Y);
            Children.Add(b);
            if (expanded)
            {
                const double inset = 3;
                var inner = new Rect(box.X + inset, box.Y + header, w - 2 * inset, h - header - inset);
                RenderLevel(child!, inner, depth + 1, theme);
            }
        });
    }
}
