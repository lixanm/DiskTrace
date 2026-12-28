using System.Windows.Controls.Primitives;
using K = System.Windows.Input.Key;

namespace DiskTrace;

// Scroll over the entire catalog, generating only the rows in the viewport.
// Nodes are indices into an immutable snapshot, not one WPF object per folder.
internal sealed class DirectoryList : ListBox
{
    readonly Func<Node, FrameworkElement> _render;
    readonly Action<Node> _activate;
    bool _binding;
    internal DirectoryList(List<Node> nodes, Node? selected, Func<Node, FrameworkElement> render,
        Action<Node> select, Action<Node> enter)
    {
        _render = render;
        _activate = enter;
        BorderThickness = new Thickness(0);
        Background = C(CardColor);
        Padding = new Thickness(0);
        ItemContainerStyle = (Style)Application.Current.FindResource("SpaceRow");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetCanContentScroll(this, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        ItemsSource = nodes;
        this.As("连续滚动的文件夹与文件列表", "SpaceList");
        SelectionChanged += (_, _) =>
        {
            if (!_binding && SelectedItem is Node n) select(n);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == K.Enter && SelectedItem is Node n) { e.Handled = true; _activate(n); }
        };
        Highlight(selected);
    }

    internal void Highlight(Node? node)
    {
        if ((Node?)SelectedItem == node) return;
        _binding = true;
        try
        {
            int i = node is { } n ? ((List<Node>)ItemsSource).IndexOf(n) : -1;
            SelectedIndex = i;
            if (i >= 0) ScrollIntoView(node!.Value);
        }
        finally { _binding = false; }
    }

    protected override DependencyObject GetContainerForItemOverride()
    {
        var row = new ListBoxItem();
        row.PreviewMouseDoubleClick += (_, e) =>
        {
            if (ItemContainerGenerator.ItemFromContainer(row) is not Node node) return;
            e.Handled = true;
            _activate(node);
        };
        return row;
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ListBoxItem row && item is Node n) row.Content = _render(n);
    }
}

public partial class MainWindow
{
    bool _allFolders = true, _catalogOpen, _focusMap, _catalogFromMap;
    string _folderFilter = "";
    BrowserSort _folderSort = BrowserSort.Allocated;
    bool _folderReverse;
    List<Node>? _catalogResult;
    sealed record CatalogRequest(string Text, BrowserSort Sort, bool Reverse);
    CatalogRequest? _pendingCatalog;
    SpaceView? _space;
    DirectoryList? _directoryList;
    int _mapDepth = 3;
    bool _sidebarActive;
    double _availableHeight = 770;

    void ResetCatalog()
    {
        _space = null;
        _catalogResult = null;
        _pendingCatalog = null;
        _directoryList = null;
        _catalogOpen = false;
        _catalogFromMap = false;
        _focusMap = false;
        _folderFilter = "";
        _folderSort = BrowserSort.Allocated;
        _folderReverse = false;
        _allFolders = true;
    }

    void SetCatalog(bool open)
    {
        if (open)
        {
            _catalogFromMap = _focusMap;
            _focusMap = false;
        }
        else
        {
            _focusMap = _catalogFromMap;
            _catalogFromMap = false;
            ClearCatalogFilter();
        }
        _catalogOpen = open;
        Render(true);
    }

    void ClearCatalogFilter()
    {
        if (_pendingCatalog != null) { _query?.Cancel(); _pendingCatalog = null; }
        _folderFilter = ""; _catalogResult = null; _folderReverse = false; _folderSort = BrowserSort.Allocated;
    }

    async Task FilterCatalog(string text, BrowserSort sort, bool reverse)
    {
        var source = _space;
        var snapshot = _b;
        if (source == null || snapshot == null || !_catalogOpen) return;
        _query?.Cancel();
        var criteria = _pendingCatalog = new CatalogRequest(text, sort, reverse);
        using var request = new CancellationTokenSource();
        _query = request;
        var token = request.Token;
        try
        {
            List<Node> Filter() => source.FilterFolders(snapshot, text, sort, reverse, token);
            // Small lists can change atomically in the input event. For larger
            // ones only the latest combination of filter and column is applied.
            bool quick = source.Folders.Count <= 256 && snapshot.Folders.Count <= 4096;
            if (!quick) _busy.Child = new ProgressBar { Height = 3, IsIndeterminate = true, BorderThickness = new Thickness(0) };
            var result = quick ? Filter() : await Task.Run(Filter, token);
            if (source != _space || request != _query || token.IsCancellationRequested || !_catalogOpen || _closing
                || !ReferenceEquals(criteria, _pendingCatalog)) return;
            _catalogResult = result;
            _folderFilter = text; _folderSort = sort; _folderReverse = reverse;
            if (_selected == null || !result.Contains(_selected.Value)) _selected = result.Count == 0 ? null : result[0];
            Render();
        }
        finally
        {
            if (ReferenceEquals(_pendingCatalog, criteria)) _pendingCatalog = null;
            if (_query == request) { _query = null; if (_loading == null) _busy.Child = null; }
        }
    }

    FrameworkElement DirectoryRows(Snapshot s, List<Node> nodes, bool full, bool paths)
    {
        long total = s.Folders[_browse.Parent].Allocated;
        var shades = new Dictionary<Node, NestedMap.Palette>();
        if (_space != null)
        {
            int index = 0;
            var level = _space.Levels[_browse.Parent];
            foreach (var node in _preferFolders && level.FolderCount > 0 ? level.Directories : level.Largest)
                shades.TryAdd(node, NestedMap.ColorFor(index++));
        }

        NestedMap.Palette Shade(Node node)
        {
            var key = node;
            while (!shades.TryGetValue(key, out var color))
            {
                if (!key.Directory || s.Folders[key.Index].Parent <= _browse.Parent) return NestedMap.ColorFor(5);
                key = Node.Folder(s.Folders[key.Index].Parent);
            }
            return shades[key];
        }

        FrameworkElement Row(Node n)
        {
            string path = n.Path(s);
            string title = n.Directory ? DemoData.Label(s.Info, path) : n.Name(s);
            long? size = n.Credited(s);
            bool alias = n.IsAlias(s);
            bool partial = n.Directory && s.Folders[n.Index].Gaps > 0 && size.HasValue;
            string amount = alias ? "硬链接别名" : size == null ? "未读取" : Occupied(size);
            var color = Shade(n);
            bool gap = n.Kind == EntryKind.Gap || size == null;
            string ink = gap ? Amber : color.Ink;
            bool directory = n.Directory || n.Kind == EntryKind.Gap && s.Gaps[n.Index].Directory;
            var name = T(title, full ? 15.5 : 14.5, Ink, true);
            string subtitle = gap ? n.Kind == EntryKind.Gap ? s.Gaps[n.Index].Reason : "未能读取" :
                partial ? "部分覆盖" : alias ? "共享占用" : Portion(size, total);
            var sub = T(full || paths ? s.Info.Volume.Root + Format.Parent(path) : subtitle, 12, Muted);
            FrameworkElement titleGroup = V(name, sub.At(top: 2)).Align(HorizontalAlignment.Stretch).At(right: 6);
            if (!directory)
                titleGroup = Lead(Icon(gap ? "info" : alias ? "link" : "doc", 16, ink).At(right: 6), titleGroup);
            var value = V(T(amount, full ? 15 : 14, ink, true).Align(HorizontalAlignment.Right),
                full ? null : T(paths ? subtitle : n.Directory ? $"{s.Folders[n.Index].Objects:N0} 个文件" : "文件", 12, partial || gap ? Amber : Muted)
                    .Align(HorizontalAlignment.Right).At(top: 2));
            FrameworkElement row;
            if (full)
            {
                var percent = V(T(subtitle, 13, partial || gap ? Amber : Muted).Align(HorizontalAlignment.Right),
                    Meter(total > 0 ? (double)(size ?? 0) / total : 0, color.Header, 4).At(top: 5));
                row = GridOf((-1, titleGroup), (142, value.Align(HorizontalAlignment.Stretch)),
                    (105, percent.Align(HorizontalAlignment.Stretch).At(left: 16)),
                    (178, T(size == null ? "未知" : Bytes(size), 13, Ink).Align(HorizontalAlignment.Right)),
                    (_compact ? 0 : 135, _compact ? null : T(Occupied(n.Logical(s)), 13, Muted).Align(HorizontalAlignment.Right)),
                    (34, Icon("right", 15, Faint).Align(HorizontalAlignment.Right)));
            }
            else
            {
                var display = Ends(titleGroup, value);
                row = V(display, Meter(total > 0 ? (double)(size ?? 0) / total : 0, color.Secondary, 3)
                    .At(0, 5, 0, 0));
            }
            row.Height = full ? 56 : 55;
            row.VerticalAlignment = VerticalAlignment.Center;
            return row.Tip(s.Info.Volume.Root + path + "\n" + (alias ? "另一条路径已计入共享占用" : Exact(size)) +
                (partial ? "\n部分覆盖，仅计入可读文件" : "")).As(title + " " + amount, "Node:" + path);
        }
        _directoryList = new DirectoryList(nodes, _selected, Row, SelectNode, EnterNode);
        if (nodes.Count == 0)
        {
            var empty = Note(_folderFilter.Length > 0 ? "没有匹配的文件夹。" : "此层没有可列出的项目。")
                .Align(HorizontalAlignment.Center);
            return Box(empty.Align(HorizontalAlignment.Stretch), Soft, 10, 8, Clear);
        }
        return _directoryList;
    }

    FrameworkElement Sidebar(Snapshot s)
    {
        var all = _space!.Folders;
        bool folders = _allFolders && all.Count > 0;
        var entries = folders ? all : _items;
        var every = Choice($"全部文件夹 {all.Count:N0}", folders, () =>
        { _allFolders = true; Render(); }).As("全部文件夹", "SideFolders");
        every.IsEnabled = all.Count > 0;
        var immediate = Choice("本层", !folders, () => { _allFolders = false; Render(); }).As("本层", "SideItems");
        var more = Btn("展开", () => SetCatalog(true), "expand", "link", true).As("展开全部文件夹", "OpenCatalog");
        more.IsEnabled = all.Count > 0;
        var title = Ends(H(every, immediate), more);
        var text = folders ? "含子目录，父子占用不可相加" : $"当前层  {_items.Count:N0} 项";
        var label = T(text, 12, Muted);
        FrameworkElement hint = folders ? label : Ends(label, BrowserOrder());
        var rows = DirectoryRows(s, entries, false, folders);
        var layout = new DockPanel();
        var top = V(title, hint.At(7, 6, 0, 8), Divider().At(bottom: 4));
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(rows);
        return Box(layout, CardColor, 10);
    }

    FrameworkElement FullCatalog(Snapshot s)
    {
        var source = _space!.Folders;
        var nodes = _catalogResult ?? source;
        var search = _searchBox = new TextBox { Width = _compact ? 152 : 222, Text = _folderFilter }
            .As("搜索文件夹名称或路径", "FolderSearch").Tip("输入名称或带反斜杠的路径，按 Enter 搜索");
        void ApplyText(string text) => Run(() => FilterCatalog(text, _pendingCatalog?.Sort ?? _folderSort,
            _pendingCatalog?.Reverse ?? _folderReverse));
        void Apply() => ApplyText(search.Text.Trim());
        search.KeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; Apply(); } };
        var find = H(SearchField(search, "搜索名称或路径"), Tool("search", "搜索文件夹", Apply, Accent).As("搜索文件夹", "FindFolders"),
            _folderFilter.Length == 0 ? null : Tool("close", "清除文件夹筛选", () => ApplyText("")));
        var caption = V(T($"全部文件夹    {nodes.Count:N0} / {source.Count:N0}", 17, Ink, true),
            T("含所有下级目录，父文件夹已包含子文件夹占用。", 12.5, Muted).At(top: 4));
        var heading = Ends(caption, H(find, Btn("返回分布图", () => SetCatalog(false), "map", "soft", true)
            .At(left: 12).As("返回分布图", "CloseCatalog")));
        Button Order(string name, BrowserSort order)
        {
            bool active = order == _folderSort;
            string sign = active ? (order == BrowserSort.Name ^ _folderReverse ? " ↑" : " ↓") : "";
            void Change()
            {
                var latest = _pendingCatalog ?? new CatalogRequest(_folderFilter, _folderSort, _folderReverse);
                Run(() => FilterCatalog(latest.Text, order, order == latest.Sort && !latest.Reverse));
            }
            return Click(T(name + sign, 13, active ? Accent : Muted, true), Change, name, Clear, 0, 6).As(name, "Order:" + order);
        }
        var columns = GridOf((-1, Order("名称与上级路径", BrowserSort.Name).Align()),
            (142, Order("已分配", BrowserSort.Allocated).Align(HorizontalAlignment.Right)), (105, T("占当前目录", 12, Muted).Align(HorizontalAlignment.Right)),
            (178, T("精确占用（字节）", 12, Muted).Align(HorizontalAlignment.Right)),
            (_compact ? 0 : 135, _compact ? null : Order("逻辑大小", BrowserSort.Logical).Align(HorizontalAlignment.Right)), (34, null));
        var layout = new DockPanel();
        var header = V(heading, columns.At(9, 10, 26, 2), Divider().At(bottom: 3));
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(DirectoryRows(s, nodes, true, true));
        return Box(layout, CardColor, 15);
    }
}
