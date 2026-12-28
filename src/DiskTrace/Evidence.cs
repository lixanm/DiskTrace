using System.Runtime.InteropServices;
using K = System.Windows.Input.Key;

namespace DiskTrace;

public partial class MainWindow
{
    FrameworkElement Evidence(Report r, Contribution group)
    {
        string path = group.Path;
        int oldFolder = r.A.FindFolder(path), newFolder = r.B.FindFolder(path);
        string label = DemoData.Label(r.B.Info, path);
        string BeforeAfter(Snapshot s, int index)
        {
            if (index >= 0)
            {
                var f = s.Folders[index];
                if (f.Gaps > 0 && f.Objects == f.Missing) return "无法读取";
                return Size(f.Allocated) + (f.Gaps > 0 ? "（部分）" : "");
            }
            return new Comparison.GapIndex(s).Find(path) == null ? "未出现" : "无法读取";
        }
        string fullPath = (newFolder < 0 && oldFolder >= 0 ? r.A : r.B).Info.Volume.Root + path;
        var pathRow = Ends(PathText(fullPath), CopyTool(fullPath).At(left: 6));
        var summary = T("目录占用   " + BeforeAfter(r.A, oldFolder) + "   →   " + BeforeAfter(r.B, newFolder), 13.5, Muted, false, true);
        var head = Ends(T(label, 17, Ink, true, true),
            (group.Net == null ? T("未计入", 15, Amber, true) : Amount(group.Net, 18, signed: true)).At(left: 8));
        var changes = group.Changes;
        _evidencePage = Math.Min(_evidencePage, Math.Max(0, (changes.Count - 1) / RowsPerPage));
        var files = V();
        foreach (var c in changes.Skip(_evidencePage * RowsPerPage).Take(RowsPerPage))
        {
            bool marked = c.Delta > 0 && _known.Contains(r.Key(c));
            string name = c.New < 0 ? r.A.Name(c.Old) : r.B.Name(c.New);
            var text = c.Label + "   " + Endpoint(r.A, c.Old, c) + " → " + Endpoint(r.B, c.New, c);
            var row = GridOf((0, Icon(marked ? "check" : c.HasPathChange ? "link" : "doc", 19, marked ? Teal : Faint).At(right: 9)),
                (-1, V(T(name, 14, Ink, true), T(text, 12, Muted, false, true).At(top: 3)).At(right: 6)),
                (0, V(c.Delta == null ? T("未计入", 13, Amber, true) : Amount(c.Delta, 14, signed: true),
                    marked ? T("已知", 12, Teal).Align(HorizontalAlignment.Right) : null).Align(HorizontalAlignment.Right)));
            files.Children.Add(Click(row, () => ChangeDetails(r, c), name + " " + text, Clear, 4, 10, true)
                .Tip(c.Reason ?? r.Path(c)).As(name + " " + text, "Evidence:" + name));
        }
        ArrowNavigation(files);
        var positive = changes.Where(c => c.Delta > 0).ToList();
        bool allKnown = positive.Count > 0 && positive.All(c => _known.Contains(r.Key(c)));
        var mark = positive.Count == 0 ? null : Btn(allKnown ? "撤销已知" : "这笔增长我知道", () =>
            Run(() => ToggleMarks(r, positive, !allKnown)), "check", "link", true)
            .As(allKnown ? "撤销已知" : "这笔增长我知道", "MarkGroup")
            .Tip("仅对所选时段内这个目录下的正向增长生效，子文件不会重复计入。");
        var view = Btn("在占用图中查看", () => ShowInBrowser(path), "map", "soft").As("在占用图中查看", "ViewFolder");
        view.IsEnabled = newFolder >= 0;
        if (!view.IsEnabled) view.Tip("终点没有这个目录，仍可查看历史文件详情。");
        return Box(V(head, pathRow.At(top: 5, bottom: 3), summary,
            Note("对整盘的贡献   " + (group.Net == null ? "未计入" : $"增加 {Size(group.Gain)}   ·   减少 {Size(group.Loss)}")).At(top: 5),
            Divider().At(top: 13, bottom: 5), Ends(T($"文件证据  {changes.Count:N0}", 13, Muted, true), mark ?? new Button { Visibility = Visibility.Collapsed }),
            files, changes.Count > RowsPerPage ? Pager(changes.Count, _evidencePage, RowsPerPage, i => { _evidencePage = i; Render(); }).Align(HorizontalAlignment.Right) : null,
            view.At(top: 15)), CardColor, _compact ? 17 : 21);
    }

    static string Endpoint(Snapshot s, int i, Change c) => i < 0 ? c.Delta == null ? "无法读取" : "未出现" :
        s.File(i).Allocated.HasValue ? Size(s.File(i).Allocated) : "无法读取";

    async Task ToggleMarks(Report r, IEnumerable<Change> items, bool mark)
    {
        if (_editing || r != _report) return;
        _editing = true;
        try
        {
            var updated = new HashSet<FileKey>(_known);
            foreach (var c in items.Where(c => c.Delta > 0))
                if (mark) updated.Add(r.Key(c)); else updated.Remove(r.Key(c));
            if (r.B.Info.Demo) _demoMarks[(r.A.Info.Id, r.B.Info.Id)] = updated;
            else
            {
                var previousState = _state;
                bool scanning = _scan != null;
                var state = await Task.Run(() =>
                {
                    _store.Mark(r, updated);
                    return _store.List();
                });
                if (!scanning && _scan == null && ReferenceEquals(_state, previousState)) _state = state;
            }
            if (r != _report) return;
            _known = updated;
            _filtered = null;
            if (_filter is ChangeFilter.Known or ChangeFilter.Pending) _groupPage = _evidencePage = 0;
        }
        finally { _editing = false; Render(); }
    }

    Window Dialog(string title, double width = 628)
    {
        StopPlayback();
        var window = new Window
        {
            Title = title + "  ·  盘迹", Owner = this, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(width, SystemParameters.WorkArea.Width - 30), MinWidth = 420,
            MaxHeight = Math.Max(330, Math.Min(830, SystemParameters.WorkArea.Height - 35)),
            SizeToContent = SizeToContent.Height, Background = C(CardColor),
            Style = (Style)Application.Current.FindResource(typeof(Window))
        };
        window.SourceInitialized += (_, _) => ThemeTitleBar(window);
        window.PreviewKeyDown += (_, e) => { if (e.Key == K.Escape) { window.Close(); e.Handled = true; } };
        return window;
    }

    static void DialogContent(Window dialog, FrameworkElement body)
    {
        dialog.Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body.At(24, 21, 24, 24)
        };
    }

    void ChangeDetails(Report r, Change c)
    {
        var dialog = Dialog("文件证据", 680);
        string path = r.Path(c);
        bool marked = _known.Contains(r.Key(c));
        Button? mark = c.Delta > 0 ? Btn(marked ? "撤销已知" : "这笔增长我知道", () =>
        {
            dialog.Close();
            Run(() => ToggleMarks(r, [c], !marked));
        }, "check", "soft") : null;
        var replaced = c.Kind is EventKind.Appear or EventKind.Disappear &&
            (c.New < 0 ? r.B : r.A).FindFile(path) is int i && i >= 0 && (c.New < 0 ? r.B : r.A).File(i).Key != r.Key(c);
        var body = V(Ends(T(Format.Leaf(path), 18, Ink, true, true), Badge(c.Label, Sign(c.Delta)).At(left: 10)),
            PairLine("对整盘净变化", c.Delta == null ? "未计入" : Delta(c.Delta) + "  ·  " + Bytes(c.Delta), Sign(c.Delta)),
            c.Reason == null ? null : Hint(c.Reason, true).At(top: 8),
            replaced ? Hint("同一路径已换成其他对象。原文件消失和新文件出现分别计入。", true).At(top: 8) : null,
            EndpointDetail("起点", r.A, c.Old, c), EndpointDetail("终点", r.B, c.New, c),
            Note("按文件标识和创建时间核对身份，按实际分配字节计算。扫描记录无法确定区间内的写入时刻或进程。").At(top: 14),
            H(mark, Btn("关闭", dialog.Close, style: "primary").At(left: 9)).Align(HorizontalAlignment.Right).At(top: 15));
        DialogContent(dialog, body);
        dialog.ShowDialog();
    }

    FrameworkElement EndpointDetail(string label, Snapshot s, int i, Change c) =>
        Box(V(T($"{label}   {s.Info.Stamp}", 13, Accent, true),
            i < 0 ? Note(Endpoint(s, i, c)).At(top: 10) : NodeDetail(s, Node.File(i)).At(top: 6)),
            Soft, 15, 10, Clear).At(top: 10);

    FrameworkElement NodeDetail(Snapshot s, Node node)
    {
        string path = node.Path(s);
        string full = s.Info.Volume.Root + path;
        var body = V(Ends(PathText(full), CopyTool(full).At(left: 9)));
        if (node.Kind == EntryKind.Gap)
        {
            body.Children.Add(Note(s.Gaps[node.Index].Detail, Amber).At(top: 6));
            return body;
        }
        body.Children.Add(PairLine("已分配空间", Size(node.Size(s)) + "  ·  " + Bytes(node.Size(s))));
        body.Children.Add(PairLine("逻辑大小", Size(node.Logical(s)) + "  ·  " + Bytes(node.Logical(s))));
        body.Children.Add(PairLine("上次修改", FileTime(node.Written(s))));
        if (!s.Info.Demo)
        {
            body.Children.Add(PairLine("创建时间", FileTime(node.Created(s))));
            body.Children.Add(PairLine("卷内文件标识", node.Key(s).ToString(), Muted, 12.5));
        }
        if (node.Directory)
        {
            var f = s.Folders[node.Index];
            body.Children.Add(PairLine("已汇总文件", $"{f.Objects:N0} 个  ·  {f.Gaps:N0} 项未覆盖"));
        }
        else
        {
            var file = s.File(node.Index);
            if (file.Links > 1 || node.IsAlias(s))
            {
                var aliases = s.PathsFor(file.Key).ToList();
                body.Children.Add(Note($"共享对象 · 系统报告 {file.Links} 条路径，本次可见 {aliases.Count} 条。只在首条规范路径计入占用。", Teal).At(top: 6));
                foreach (var alias in aliases)
                {
                    var other = s.Info.Volume.Root + s.FilePath(alias);
                    body.Children.Add(Ends(PathText(other), CopyTool(other)));
                }
            }
            if ((file.Attributes & 0xA00) != 0)
                body.Children.Add(Note("压缩或稀疏文件，采用系统返回的实际存储量。").At(top: 7));
            var gap = s.Gaps.FirstOrDefault(g => g.Path == path);
            if (gap != null) body.Children.Add(Note(gap.Detail, Amber).At(top: 6));
        }
        var location = ExplorerTarget.From(s, node);
        var locate = Btn("在资源管理器中打开", () => Reveal(location), "explore", "outline", true).Align(HorizontalAlignment.Right);
        locate.IsEnabled = location.Unavailable == null;
        locate.Tip(location.Unavailable ?? (node.Directory ? "打开此文件夹" : "打开所在文件夹并选中此文件"));
        body.Children.Add(locate.At(top: 10));
        return body;
    }

    void BrowserDetails(Snapshot s, Node node)
    {
        var dialog = Dialog(node.Directory ? "目录详情" : "文件详情");
        var body = V(T(node.Name(s), 18, Ink, true, true), Note("截至  " + s.Info.Stamp).At(top: 4),
            Divider().At(top: 12, bottom: 9), NodeDetail(s, node),
            Btn("关闭", dialog.Close, style: "primary").Align(HorizontalAlignment.Right).At(top: 18));
        DialogContent(dialog, body);
        dialog.ShowDialog();
    }

    void Reveal(ExplorerTarget target)
    {
        var parent = OwnedWindows.OfType<Window>().LastOrDefault() ?? this;
        var thread = new Thread(() =>
        {
            try { FileLocation.Reveal(target); }
            catch (Exception e)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_closing) return;
                    MessageBox.Show(parent.IsVisible ? parent : this, ErrorText(e), "无法定位", MessageBoxButton.OK, MessageBoxImage.Information);
                });
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    Button CopyTool(string text)
    {
        Button button = null!;
        button = Tool("copy", "复制完整路径", () =>
        {
            try
            {
                _writeClipboard(text);
                button.Content = Icon("check", 17, Teal);
                button.Tip("已复制");
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (_, _) => { timer.Stop(); button.Content = Icon("copy", 17); button.Tip("复制完整路径"); };
                timer.Start();
            }
            catch (ExternalException) { MessageBox.Show("剪贴板当前不可用，请重试。", "盘迹"); }
        }, size: 17);
        return button;
    }

    void Coverage(params Snapshot[] snapshots) => Coverage(null, null, snapshots);

    void Coverage(string? reason, ResidualAnalysis? changes, params Snapshot[] snapshots)
    {
        var dialog = Dialog("扫描覆盖清单", 750);
        var root = V(CoverageBody(reason, changes, snapshots));
        root.Children.Add(Btn("关闭", dialog.Close, style: "primary").Align(HorizontalAlignment.Right).At(top: 15));
        DialogContent(dialog, root);
        dialog.ShowDialog();
    }

    internal FrameworkElement CoverageBody(string? reason, ResidualAnalysis? changes, params Snapshot[] snapshots)
    {
        var root = V(T(changes != null ? "仅在一端出现的跳过记录" : reason ?? "扫描覆盖清单", 20, Ink, true),
            Note("两个时间点的未覆盖区域都要考虑。缺少一端读数时，不把访问权限变化计为文件出现或消失。").At(top: 6, bottom: 7));
        foreach (var s in snapshots)
        {
            IReadOnlyList<Gap> source = changes != null ? s == snapshots[0] ? changes.StartGaps : changes.EndGaps
                : reason == null ? s.Gaps : s.Gaps.Where(g => g.Reason == reason).ToArray();
            var entries = V();
            int page = 0;
            string keyword = "";
            var search = new TextBox { MinWidth = 140, MaxWidth = 215 }.As("筛选路径或原因").Tip("按路径或原因筛选，按 Enter 搜索");
            void Refill()
            {
                entries.Children.Clear();
                var values = string.IsNullOrWhiteSpace(keyword) ? source :
                    source.Where(g => g.Path.Contains(keyword, StringComparison.OrdinalIgnoreCase) || g.Detail.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var gap in values.Skip(page * 8).Take(8))
                {
                    var path = s.Info.Volume.Root + gap.Path;
                    var item = V(PathText(path), Note((gap.Directory ? "目录及下级" : "单项") + "  ·  " + gap.Detail, gap.Excluded ? Muted : Amber).At(top: 3));
                    entries.Children.Add(Divider().At(top: 8, bottom: 8));
                    entries.Children.Add(Ends(item, CopyTool(path)));
                }
                entries.Children.Add(Ends(T($"共 {values.Count:N0} 项", 12, Muted),
                    Pager(values.Count, page, 8, i => { page = i; Refill(); })).At(top: 10));
            }
            void Filter() { page = 0; keyword = search.Text.Trim(); Refill(); }
            search.KeyDown += (_, e) => { if (e.Key == K.Enter) Filter(); };
            Refill();
            var panel = V(T($"{s.Info.Volume.Drive}  {s.Info.Stamp}   ·   {s.Info.Trigger}记录", 15, Ink, true),
                Note($"开始  {s.Info.Start.ToLocalTime():yyyy-MM-dd HH:mm:ss}     采样  {s.Info.Sample.ToLocalTime():yyyy-MM-dd HH:mm:ss}     耗时  {Duration(s.Info.Duration)}").At(top: 5),
                Note($"卷身份  {s.Info.Volume.GuidPath}  ·  {s.Info.Volume.Serial:X8}     {s.Info.Metric}").At(top: 4),
                Ends(Note($"{s.Info.FileCount:N0} 个文件对象  ·  {s.Gaps.Count:N0} 项跳过或未读取"), H(search, Tool("search", "筛选清单", Filter))).At(top: 8), entries);
            root.Children.Add(Box(panel, Soft, 16, 10, Clear).At(top: 12));
        }
        return root;
    }
}
