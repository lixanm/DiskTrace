using K = System.Windows.Input.Key;

namespace DiskTrace;

public partial class MainWindow
{
    Border? _mapContext, _mapSelection;
    double _mapReturnOffset;

    // Keep the path, selection and search in one fixed-height row. The canvas
    // is the last child of a DockPanel and gets every remaining pixel.
    FrameworkElement FocusLocation(Snapshot s)
    {
        var up = Tool("up", "返回上层  Alt+↑", BrowserBack, Accent, 17).As("返回上层  Alt+↑", "MapUp");
        up.IsEnabled = _browse.Parent != 0 || _backStack.Count != 0;
        var here = Node.Folder(_browse.Parent);
        var path = s.Info.Volume.Root + here.Path(s);
        var size = here.Credited(s);
        var name = T(_browse.Parent == 0 ? s.Info.Volume.Root : here.Name(s), 14, Ink, true);
        name.MaxWidth = _viewport < 790 ? 74 : _narrow ? 105 : _compact ? 148 : 230;
        name.Tip(path + "\n" + Exact(size));
        FrameworkElement trail = name;
        if (_browse.Parent != 0)
        {
            Button Jump(int id, string label, string key)
            {
                var caption = T(label, 13, Accent, true);
                caption.MaxWidth = 100;
                string pathLabel = s.Info.Volume.Root + s.FolderPath(id);
                return Click(caption, () =>
                {
                    _backStack.Clear();
                    Run(() => UpdateBrowser(new(id), scroll: 0));
                }, pathLabel, Clear, 4, 4).As(pathLabel, key).Tip(pathLabel);
            }
            int parent = s.Folders[_browse.Parent].Parent;
            bool showParent = parent > 0 && !_compact;
            bool ellipsis = parent > 0 && (!showParent || s.Folders[parent].Parent > 0);
            trail = H(Jump(0, s.Info.Volume.Drive, "MapRoot"),
                ellipsis ? T("…", 13, Muted).At(left: 2, right: 2) : null,
                showParent ? Icon("right", 12, Faint) : null,
                showParent ? Jump(parent, s.Folders[parent].Name, "MapParent") : null,
                Icon("right", 12, Faint).At(right: 4), name);
        }
        var tag = Demo ? Badge("模拟数据", Amber, Sand) : IsOld ? Badge("历史占用", Amber, Sand) : null;
        var origin = H(up, trail, !_narrow ? T(Occupied(size), 13, Muted, true).Tip(Exact(size)).At(left: 9) : null,
            tag?.At(left: 9), new Border { Width = 1, Height = 18, Background = C(Line) }.At(12, 0, 9));
        _mapSelection = new Border { Child = _selected is { } node ? FocusSelection(s, node) : null };
        return Lead(origin, _mapSelection);
    }

    FrameworkElement FocusSelection(Snapshot s, Node item)
    {
        long? bytes = item.Credited(s);
        string path = s.Info.Volume.Root + item.Path(s);
        string title = item.Directory ? DemoData.Label(s.Info, item.Path(s)) : item.Name(s);
        var label = T(title, 13.5, Ink, true);
        var amount = T(bytes.HasValue ? Occupied(bytes) : "未读取", 13.5, Accent, true);
        var metric = H(amount, !_compact && bytes.HasValue ? T(Bytes(bytes), 12.5, Muted).At(left: 10) : null,
            !_narrow ? Icon("info", 15, Accent).At(left: 8) : null);
        var caption = Ends(label.At(right: 8), metric);
        caption.MaxWidth = 545;
        caption.HorizontalAlignment = HorizontalAlignment.Left;
        return Click(caption, () => BrowserDetails(s, item), title + " 详情", Clear, 3, 4, true)
            .As(title + " " + amount.Text, "MapSelection")
            .Tip(path + "\n" + Exact(bytes) + "\n单击查看详情");
    }

    void ShowMapSearch()
    {
        if (!MapFillsWindow || _mapContext == null) return;
        if (_searchBox == null)
        {
            var field = _searchBox = new TextBox { VerticalAlignment = VerticalAlignment.Center };
            field.As("按名称搜索整个记录", "Search");
            void Apply()
            {
                string term = field.Text.Trim();
                if (term.Length == 0) { HideMapSearch(); return; }
                RememberLocation();
                Run(() => UpdateBrowser(new(0, term), scroll: 0));
            }
            field.KeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; Apply(); } };
            _mapContext.Child = Ends(SearchField(field, "搜索文件或目录").At(left: 5),
                H(Tool("search", "搜索整个记录", Apply, Accent),
                    Tool("close", "关闭搜索", HideMapSearch, Muted).As("关闭搜索", "CloseMapSearch")));
        }
        _searchBox.Focus();
        _searchBox.SelectAll();
    }

    void HideMapSearch()
    {
        _searchBox = null;
        if (MapFillsWindow && _mapContext != null && _b != null) _mapContext.Child = FocusLocation(_b);
    }
}
