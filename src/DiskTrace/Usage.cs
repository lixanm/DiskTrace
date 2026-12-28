using K = System.Windows.Input.Key;
using System.Windows.Automation;

namespace DiskTrace;

public partial class MainWindow
{
    const int BrowserPageSize = 8;
    Guid? _browserId;
    List<Node> _rootItems = [];
    TextBox? _searchBox;
    List<Node> _items = [];
    List<Node> _ranked = [];
    long _otherTotal;
    MapItems _otherKind;
    List<Node>? _other;
    int _itemPage;
    Node? _selected;
    BrowserQuery _browse = new();
    readonly Dictionary<Node, Button> _visibleRows = [];
    sealed record BrowseLocation(BrowserQuery Query, Node? Selection, int Page, double Offset, List<Node>? Other,
        bool Catalog, string Filter, BrowserSort Sort, bool Reverse, bool AllFolders, bool FocusMap,
        bool FromMap, MapItems Group);
    readonly Stack<BrowseLocation> _backStack = new();
    NestedMap? _map;
    bool _preferFolders = true;
    Border? _nodeDetails;
    CancellationTokenSource? _query;
    bool _querying => _query != null;

    void ClearBrowser()
    {
        _query?.Cancel();
        ResetCatalog();
        _browserId = null;
        _backStack.Clear();
        _visibleRows.Clear();
        _items = [];
        _ranked = [];
        _otherTotal = 0;
        _otherKind = MapItems.Any;
        _rootItems = [];
        _searchBox = null;
        _selected = null; _other = null;
        _map = null; _nodeDetails = _mapContext = _mapSelection = null;
        _leftSpacePanel = _rightSpacePanel = null;
        _itemPage = 0;
        _browse = new();
    }

    async Task UpdateBrowser(BrowserQuery query, Node? select = null, bool render = true, int page = 0,
        List<Node>? other = null, double? scroll = null, MapRemainder? aggregate = null, BrowseLocation? restore = null)
    {
        if (_b is not { } s) return;
        _query?.Cancel();
        using var request = new CancellationTokenSource();
        _query = request;
        var token = request.Token;
        if (render) _busy.Child = new ProgressBar { Height = 3, IsIndeterminate = true, BorderThickness = new Thickness(0) };
        try
        {
            var data = await Task.Run(() =>
            {
                if (other != null || aggregate != null)
                {
                    var subset = aggregate?.Read(s, token) ?? new List<Node>(other!);
                    query.SortItems(s, subset, token);
                    return (items: subset, ranked: new List<Node>(), total: subset.Sum(n => n.Credited(s) ?? 0),
                        space: (SpaceView?)null, catalog: (List<Node>?)null);
                }
                var items = query.Run(s, token);
                var ranked = items;
                if (!query.Global && (query.Sort != BrowserSort.Allocated || query.Reverse))
                {
                    ranked = new List<Node>(items);
                    new BrowserQuery().SortItems(s, ranked, token);
                }
                var space = query.Global ? null : SpaceView.Build(s, query.Parent, ranked, token);
                var catalog = restore is { Catalog: true }
                    ? space?.FilterFolders(s, restore.Filter, restore.Sort, restore.Reverse, token) : null;
                return (items, ranked, total: 0L, space, catalog);
            }, token);
            if (_query != request || token.IsCancellationRequested || s != _b || _closing) return;
            // A drill-down remembers the selection. The user's most recent
            // enlarge/restore choice wins when navigating up within the map.
            bool focus = restore == null ? _focusMap || _catalogFromMap :
                _space != null && !restore.Catalog ? _focusMap : restore.FocusMap;
            bool folders = restore?.AllFolders ?? _allFolders;
            ResetCatalog();
            (_items, _ranked, _otherTotal, _space, _catalogResult) = data;
            _focusMap = focus && _space != null;
            _allFolders = folders;
            if (_catalogResult != null && restore != null)
            {
                _catalogOpen = true;
                _catalogFromMap = restore.FromMap;
                _folderFilter = restore.Filter;
                _folderSort = restore.Sort;
                _folderReverse = restore.Reverse;
            }
            _other = other == null && aggregate == null ? null : _items;
            _otherKind = _other == null ? MapItems.Any : aggregate?.Kind ?? restore?.Group ?? _otherKind;
            _browserId = s.Info.Id;
            _browse = query;
            int index = select.HasValue ? _items.IndexOf(select.Value) : -1;
            _itemPage = index >= 0 ? index / BrowserPageSize : Math.Min(page, Math.Max(0, (_items.Count - 1) / BrowserPageSize));
            _selected = index >= 0 || select.HasValue && _space != null ? select :
                _items.Count > 0 ? _items[_itemPage * BrowserPageSize] : null;
            if (render && _screen == Screen.Usage)
            {
                Render();
                if (scroll.HasValue) _scroller.ScrollToVerticalOffset(scroll.Value);
            }
        }
        finally
        {
            if (_query == request) { _query = null; if (_loading == null) _busy.Child = null; }
        }
    }

    void ShowInBrowser(string path)
    {
        if (_b == null) return;
        var index = _b.FindFolder(path);
        if (index < 0) { Message("终点没有此目录。", true); return; }
        StopPlayback();
        _screen = Screen.Usage;
        _backStack.Clear();
        Run(() => UpdateBrowser(new(Math.Max(0, _b.Folders[index].Parent)), index == 0 ? null : Node.Folder(index), scroll: 0));
    }

    void RememberLocation() => _backStack.Push(new(_browse, _selected, _itemPage, _scroller.VerticalOffset,
        _other, _catalogOpen, _folderFilter, _folderSort, _folderReverse, _allFolders, _focusMap, _catalogFromMap, _otherKind));

    void EnterNode(Node node)
    {
        if (_b == null) return;
        if (!node.Directory) { BrowserDetails(_b, node); return; }
        _selected = node;
        RememberLocation();
        Run(() => UpdateBrowser(new(node.Index, Sort: _browse.Sort, Reverse: _browse.Reverse), scroll: 0));
    }

    void BrowserBack()
    {
        if (_b == null) return;
        if (_backStack.TryPop(out var state))
            Run(() => UpdateBrowser(state.Query, state.Selection, page: state.Page, other: state.Other,
                scroll: state.Offset, restore: state));
        else if (_browse.Parent != 0)
            Run(() => UpdateBrowser(new(_b.Folders[_browse.Parent].Parent), Node.Folder(_browse.Parent)));
        else if (_browse.Global || _other != null) Run(() => UpdateBrowser(new()));
    }

    void SelectNode(Node node)
    {
        if (_b == null) return;
        _selected = node;
        if (_space != null)
        {
            _directoryList?.Highlight(node);
            _map?.Select(node);
            if (_mapSelection != null) _mapSelection.Child = FocusSelection(_b, node);
            if (_nodeDetails != null) _nodeDetails.Child = SelectionDetail(_b, node);
            return;
        }
        if (!_visibleRows.ContainsKey(node))
        {
            _itemPage = Math.Max(0, _items.IndexOf(node) / BrowserPageSize);
            Render();
            return;
        }
        foreach (var (n, button) in _visibleRows) button.Background = C(node == n ? Pale : Clear);
        _map?.Select(node);
        if (_nodeDetails != null) _nodeDetails.Child = SelectionDetail(_b, node);
    }

    FrameworkElement UsagePage()
    {
        var s = _b!;
        _map = null;
        _searchBox = null;
        _nodeDetails = _mapContext = _mapSelection = null;
        _directoryList = null;
        _leftSpacePanel = _rightSpacePanel = null;
        _visibleRows.Clear();
        _sidebarActive = false;
        if (MapFillsWindow) return MapPanel(s);
        var h = s.Info;
        var time = Picker((IsOld ? "历史占用  " : "截至  ") + h.Stamp, "clock", menu =>
        {
            foreach (var x in _history)
                menu.Add(x.Stamp + "   " + Size(x.Allocated), () => Run(() => LoadRange(_history.FirstOrDefault(y => y.BlockReason(x) == null), x, Screen.Usage)), x.Id == h.Id);
        }, true);
        var title = PageTitle(ShortTitle(_volume.Title) + "  ·  当前占用", time);
        FrameworkElement? alert = null;
        if (IsOld)
            alert = Hint($"历史占用 · 截至 {h.Stamp}，按当时保存的路径和分配量展示。", false,
                Btn("回到最新", () => Run(() => DefaultView(Screen.Usage)), "refresh", "link", true));
        else if (_a == null && !Demo)
        {
            var plan = _prefs.Plan(h.Volume.Key);
            alert = Hint(_history.Count == 1 ? "已保存第一份记录。下次扫描后，就能看到哪些文件变大了。" : "还需要一份更早的兼容记录才能计算变化。", false,
                !plan.Enabled ? Btn("设置每日记录", () => Navigate(Screen.Settings), "clock", "link", true) : null);
        }
        bool expanded = _catalogOpen;
        _hasUsageHint = alert != null && !expanded;
        var tools = BrowserTools();
        FrameworkElement layout;
        if (_space == null) layout = FileList(s);
        else if (_catalogOpen)
        {
            _leftSpacePanel = layout = FullCatalog(s);
        }
        else
        {
            _leftSpacePanel = MapPanel(s);
            _rightSpacePanel = Sidebar(s);
            _sidebarActive = true;
            layout = _narrow ? V(_leftSpacePanel, _rightSpacePanel.At(top: 10))
                : GridOf((-1, _leftSpacePanel), (12, null), (Math.Clamp(_viewport * .285, 309, 435), _rightSpacePanel));
        }
        FitSpacePanels();
        _nodeDetails = Box(_selected.HasValue ? SelectionDetail(s, _selected.Value) : Note("没有选中项目。"), CardColor, 11);
        title.Margin = new Thickness(0, 0, 0, 9);
        return V(expanded ? null : title,
            _hasUsageHint ? alert?.At(bottom: 9) : null,
            expanded ? null : UsageSummary(s).At(bottom: 8), tools.At(bottom: 8),
            _browse.Recent ? Hint("这里列出扫描结束前 168 小时内修改过的文件。修改时间只提供线索，无法据此确定增加了多少。").At(bottom: 10) : null,
            layout, _nodeDetails.At(top: 9));
    }

    FrameworkElement? _leftSpacePanel, _rightSpacePanel;
    bool _hasUsageHint;

    void FitSpacePanels()
    {
        if (_screen != Screen.Usage || _leftSpacePanel == null) return;
        bool expanded = _catalogOpen;
        // On short screens fit the entire colored map or the scrolling table.
        // A selected row's details can still be reached below the fold.
        double reserve = expanded ? Math.Clamp(_availableHeight - 520, 130, 218) :
            _narrow ? 275 : Math.Clamp(_availableHeight - 490, 290, 361);
        if (!expanded && !_compact && !Demo) reserve += 18;
        if (_hasUsageHint) reserve += 49;
        double h = Math.Max(expanded ? 275 : 302, _availableHeight - reserve);
        _leftSpacePanel.Height = h;
        if (_sidebarActive && _rightSpacePanel != null)
            _rightSpacePanel.Height = _narrow ? Math.Clamp(h, 345, 520) : h;
    }

    void ToggleMapFocus()
    {
        if (_space == null) return;
        if (_catalogOpen) ClearCatalogFilter();
        _focusMap = !_focusMap;
        _catalogOpen = false;
        _catalogFromMap = false;
        if (_focusMap) _mapReturnOffset = _scroller.VerticalOffset;
        Render(true);
        if (!_focusMap && _mapReturnOffset > 0) _scroller.ScrollToVerticalOffset(_mapReturnOffset);
    }

    FrameworkElement MapPanel(Snapshot s)
    {
        var panel = new DockPanel { Background = C(CardColor) };
        long? measured = Node.Folder(_browse.Parent).Credited(s);
        void Depth(int delta) { _mapDepth = Math.Clamp(_mapDepth + delta, 1, SpaceView.MaxDepth); Render(); }
        var fewer = Tool("less", "少显示一层", () => Depth(-1), Accent, 16).As("少显示一层", "MapLess");
        var more = Tool("more", "多显示一层", () => Depth(1), Accent, 16).As("多显示一层", "MapMore");
        fewer.IsEnabled = _mapDepth > 1;
        more.IsEnabled = _mapDepth < SpaceView.MaxDepth;
        var depth = H(fewer, T($"{_mapDepth} 层", 13, Ink, true).At(5, 0, 5), more);
        var switchView = Btn(_focusMap ? "退出大图" : "放大", ToggleMapFocus,
            _focusMap ? "contract" : "expand", "soft", true)
            .As("切换大图", "FocusMap").Tip(_focusMap ? "退出大图    Esc / F11" : "铺满窗口    F11");
        Button? catalog = _focusMap && _narrow
            ? Tool("list", "查看全部文件夹", () => SetCatalog(true), Accent)
            : _narrow || _focusMap ? Btn("全部文件夹", () => SetCatalog(true), "list", "outline", true) : null;
        catalog?.At(right: 7).As("查看全部文件夹", "MapCatalog");
        var folders = _space!.Levels[_browse.Parent].FolderCount > 0
            ? Choice("文件夹优先", _preferFolders, () => { _preferFolders = !_preferFolders; Render(); })
                .As("文件夹优先", "PreferFolders")
                .Tip("开启时，文件夹保留为大色块，同层文件合并显示。关闭后可同时看见文件。")
            : null;
        var controls = H(_focusMap ? Tool("search", "搜索文件或目录  Ctrl+F", ShowMapSearch, Accent, 17)
                .As("搜索文件或目录", "MapSearch").At(right: 5) : null,
            depth.At(right: 7), folders?.At(right: 7), catalog, switchView);
        FrameworkElement head;
        if (_focusMap)
        {
            _mapContext = new Border { Child = FocusLocation(s) };
            head = Ends(_mapContext.At(right: 6), controls).At(4, 0, 6);
            head.Height = 40;
        }
        else
        {
            var title = H(Icon("layers", 20, Accent).At(right: 6), T("空间分布", 16.5, Ink, true),
                T("    " + (measured.HasValue ? Occupied(measured) : "未读取"), 14.5, Muted, true).Tip(Exact(measured)));
            head = Ends(title, controls).At(4, 0, 2, 7);
        }
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        if (!_focusMap)
        {
            var foot = Ends(T("按已分配空间绘制，双击放大，右键复制路径或在资源管理器中打开", 12, Muted),
                T($"{_items.Count:N0} 项", 12, Muted)).At(4, 5, 4, 0);
            DockPanel.SetDock(foot, Dock.Bottom);
            panel.Children.Add(foot);
        }
        _map = new NestedMap(s, _space!, _selected, _mapDepth, Binary, _preferFolders, SelectNode, EnterNode, rest =>
        {
            RememberLocation();
            Run(() => UpdateBrowser(new(rest.Parent), aggregate: rest, scroll: 0));
        }, new TileMenu(CopyTilePath, Reveal));
        if (_focusMap) _map.Margin = new Thickness(2, 0, 2, 2);
        panel.Children.Add(_map);
        return _focusMap ? panel : Box(panel, CardColor, 10);
    }

    static Grid SearchField(TextBox search, string prompt)
    {
        var hint = T(prompt, 13, Faint).At(left: 12);
        hint.IsHitTestVisible = false;
        void UpdateHint() => hint.Visibility = search.Text.Length == 0 && !search.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        search.TextChanged += (_, _) => UpdateHint();
        search.GotKeyboardFocus += (_, _) => UpdateHint();
        search.LostKeyboardFocus += (_, _) => UpdateHint();
        UpdateHint();
        var panel = new Grid();
        panel.Children.Add(search);
        panel.Children.Add(hint);
        return panel;
    }

    FrameworkElement BrowserTools()
    {
        var s = _b!;
        var back = Tool("up", "返回上层  Alt+↑", BrowserBack, Accent);
        back.IsEnabled = _browse.Parent != 0 || _browse.Global || _other != null || _backStack.Count != 0;
        var crumbs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        int id = _browse.Parent;
        var chain = new Stack<int>();
        for (int i = id; i >= 0; i = s.Folders[i].Parent) chain.Push(i);
        while (chain.Count > 0)
        {
            int index = chain.Pop();
            string name = index == 0 ? _volume.Drive : s.Folders[index].Name;
            if (index != 0) crumbs.Children.Add(Icon("right", 12, Faint));
            if (chain.Count > 3 && index != 0)
            {
                while (chain.Count > 3) chain.Pop();
                crumbs.Children.Add(T("…", 13, Muted));
                continue;
            }
            var label = T(name, 13.5, index == id ? Ink : Accent, true);
            label.MaxWidth = 145;
            crumbs.Children.Add(Click(label, () =>
            {
                _backStack.Clear();
                Run(() => UpdateBrowser(new(index)));
            }, name, Clear, 6, 6).Tip(s.Info.Volume.Root + s.FolderPath(index)));
        }
        if (_browse.Global || _other != null)
        {
            crumbs.Children.Add(Icon("right", 13));
            string group = _otherKind switch
            {
                MapItems.Files => "本层文件",
                MapItems.Folders => "其他文件夹",
                _ => "其他项目"
            };
            crumbs.Children.Add(T(_other != null ? group : _browse.Recent ? "近 7 天修改" : "搜索结果", 13.5, Accent, true).At(left: 5));
        }
        var search = _searchBox = new TextBox { Width = _compact ? 148 : 195, Text = _browse.Search, VerticalAlignment = VerticalAlignment.Center }
            .As("按名称搜索整个记录", "Search").Tip("按名称搜索整个记录  Ctrl+F");
        var searchPanel = SearchField(search, "搜索文件或目录");
        void Search()
        {
            if (!_browse.Global) RememberLocation();
            Run(() => UpdateBrowser(new(0, search.Text.Trim(), _browse.Recent)));
        }
        search.KeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; Search(); } };
        var recent = Choice("近 7 天修改", _browse.Recent, () =>
        {
            if (_browse.Recent) { BrowserBack(); return; }
            RememberLocation();
            Run(() => UpdateBrowser(new(Recent: true)));
        }).As("近 7 天修改", "Recent");
        void ClearSearch()
        {
            if (_backStack.TryPeek(out var state) && state.FocusMap) { BrowserBack(); return; }
            _backStack.Clear();
            Run(() => UpdateBrowser(new()));
        }
        var controls = H(recent.At(right: 7), searchPanel, Tool("search", "搜索整个记录", Search, Accent),
            _browse.Global || _other != null ? Tool("close", "清除筛选", ClearSearch) : null);
        if (_catalogOpen)
        {
            var info = H(Demo ? Badge("模拟数据", Amber, Sand).At(right: 8) : null,
                T((IsOld ? "历史  " : "截至  ") + (_compact ? s.Info.ShortStamp : s.Info.Stamp), 13, Muted)
                    .Tip(s.Info.Stamp).At(right: 12),
                UnitSwitch(), CapacityButton(s.Info.Volume, s.Info).At(left: 5));
            return GridOf((0, back), (-1, crumbs), (0, info));
        }
        return GridOf((0, back), (-1, crumbs), (0, controls));
    }

    Button BrowserOrder()
    {
        string[] labels = ["已分配", "逻辑大小", "名称", "修改时间"];
        bool ascending = (_browse.Sort == BrowserSort.Name) != _browse.Reverse;
        var sort = Picker(labels[(int)_browse.Sort] + (ascending ? " ↑" : " ↓"), "sort", menu =>
        {
            foreach (var o in Enum.GetValues<BrowserSort>())
            {
                var option = o;
                bool reverse = option == _browse.Sort && !_browse.Reverse;
                menu.Add(labels[(int)o] + ((o == BrowserSort.Name) != reverse ? " · 升序" : " · 降序"), () =>
                {
                    var q = _browse with { Sort = option, Reverse = reverse };
                    Run(() => UpdateBrowser(q, other: _other));
                }, _browse.Sort == option);
            }
        }, true);
        return sort.As("排序", "ItemOrder");
    }

    FrameworkElement FileList(Snapshot s)
    {
        _visibleRows.Clear();
        bool wide = _browse.Global || _other != null;
        var sort = BrowserOrder();
        string title = _browse.Global ? "文件线索" : "文件树";
        var head = Ends(H(T(title, 16.5, Ink, true), T($"  {_items.Count:N0} 项", 12.5, Muted)), sort);
        var rows = V();
        long total = s.Folders[_browse.Parent].Allocated;
        if (_other != null) total = _otherTotal;

        Grid Columns(UIElement name, UIElement amount, UIElement? percent, UIElement length, UIElement? time)
        {
            return GridOf((-1, name), (_compact ? 84 : 95, amount), (_browse.Global ? 0 : 65, percent),
                (_compact ? 85 : 98, length), (wide ? 159 : 0, time));
        }
        TextBlock Col(string text) => T(text, 12, Muted).Align(HorizontalAlignment.Right);
        var columns = Columns(T("名称", 12, Muted), Col("已分配"), !_browse.Global ? Col("占比") : null, Col("逻辑大小"), wide ? Col("修改时间") : null);
        foreach (var node in _items.Skip(_itemPage * BrowserPageSize).Take(BrowserPageSize))
        {
            string name = node.Name(s), path = node.Path(s);
            long? allocated = node.Credited(s);
            bool alias = node.IsAlias(s);
            string size = alias ? "别名" : allocated.HasValue ? Occupied(allocated) : "未读取";
            string percent = total > 0 && allocated.HasValue ? allocated.Value > 0 && allocated.Value / (double)total < .0005 ? "<0.1%" :
                (allocated.Value / (double)total).ToString("0.#%") : "—";
            string label = node.Directory ? DemoData.Label(s.Info, path) : name;
            var info = V(T(label, 13.5, Ink, node.Directory), wide ? T(s.Info.Volume.Root + Format.Parent(path), 12, Muted).At(top: 3) : null);
            FrameworkElement itemLabel = node.Directory ? info :
                Lead(Icon(node.Kind == EntryKind.Gap ? "info" : alias ? "link" : "doc", 17, alias ? Teal : Faint).At(right: 7), info);
            var row = Columns(itemLabel.At(right: 6),
                T(size, 13.5, allocated == null ? Amber : Ink, true).Align(HorizontalAlignment.Right),
                _browse.Global ? null : Col(percent), Col(Occupied(node.Logical(s))), wide ? Col(FileTime(node.Written(s))) : null);
            var button = Click(row, () => SelectNode(node), name, _selected == node ? Pale : Clear, 7, wide ? 9 : 7, true)
                .Tip(s.Info.Volume.Root + path + "\n" + (alias ? "硬链接别名，已在规范路径计入" : "已分配  " + Bytes(allocated)))
                .As(label + "  " + size, "Node:" + path);
            button.PreviewMouseDoubleClick += (_, e) => { e.Handled = true; EnterNode(node); };
            button.PreviewKeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; EnterNode(node); } };
            button.GotKeyboardFocus += (_, _) => SelectNode(node);
            _visibleRows[node] = button;
            rows.Children.Add(button);
        }
        ArrowNavigation(rows);
        if (_items.Count == 0)
        {
            var node = s.Folders[_browse.Parent];
            rows.Children.Add(Note(_browse.Global ? "没有找到符合条件的文件。" : node.Gaps > 0 ? "此目录存在未能读取的区域。" : "这个目录没有可见项目。")
                .Align(HorizontalAlignment.Center).At(top: 36, bottom: 36));
        }
        var foot = _items.Count > BrowserPageSize ? Pager(_items.Count, _itemPage, BrowserPageSize, i =>
        { _itemPage = i; _selected = _items[i * BrowserPageSize]; Render(); }).Align(HorizontalAlignment.Right).At(top: 5) : null;
        return Box(V(head.At(5, 2, 4, 10), columns.At(7, 0, 7, 7), Divider().At(5, 0, 5, 5), rows, foot), CardColor, 12);
    }

    FrameworkElement SelectionDetail(Snapshot s, Node node)
    {
        var path = node.Path(s);
        string full = s.Info.Volume.Root + path;
        var value = node.Kind == EntryKind.Gap ? null : node.Size(s);
        long? contribution = null;
        if (_report is { N: not null } r && node.Kind != EntryKind.Gap && value != null)
        {
            contribution = node.Directory ? r.FolderContribution(path) : 0;
            if (!node.Directory)
            {
                var key = node.Key(s);
                var change = r.Groups.SelectMany(g => g.Changes).FirstOrDefault(c => r.Key(c) == key);
                if (change.Kind != EventKind.None) contribution = change.Delta;
            }
        }
        string changeText = _report == null ? "没有可比记录" :
            contribution == null ? "同期不可比" : $"对整盘的净变化  {Delta(contribution)}";
        var actions = Flow(node.Directory ? Btn("进入目录", () => EnterNode(node), "right", "soft", true).At(right: 6) : null,
            Btn("查看详情", () => BrowserDetails(s, node), "doc", "outline", true).At(right: 6),
            node.Kind != EntryKind.Gap && !s.Info.Demo
                ? Btn(node.Directory ? "打开" : "定位", () => Reveal(ExplorerTarget.From(s, node)), "explore", "outline", true)
                    .Tip(node.Directory ? "在资源管理器中打开" : "在资源管理器中选中此文件")
                : null);
        return V(Ends(Flow(T("已分配  ", 13, Muted), T(Occupied(value), 16, Ink, true).Tip(Exact(value)),
                    value.HasValue ? T("   " + Bytes(value), 13, Muted).At(right: 10) : null,
                    T("     " + changeText, 13, Sign(contribution), true)),
                actions),
            Ends(PathText(full), CopyTool(full)).At(top: 2),
            node.IsAlias(s) ? Note("此项为硬链接别名，已分配空间在另一条可见路径计入。", Teal) : null,
            node.Directory && s.Folders[node.Index].Gaps > 0 ? Note($"此目录有 {s.Folders[node.Index].Gaps:N0} 项未覆盖，占用仅包含可读取的文件。", Amber) : null,
            node.Kind == EntryKind.Gap ? Note(s.Gaps[node.Index].Detail, Amber) : null);
    }
}
