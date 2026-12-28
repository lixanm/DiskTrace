using System.Globalization;
using K = System.Windows.Input.Key;

namespace DiskTrace;

public partial class MainWindow
{
    internal static readonly TimeSpan ReplayInterval = TimeSpan.FromMilliseconds(2800);
    int HistoryLayout => _availableHeight < 650 ? 0 : _availableHeight < 735 ? 1 : 2;
    CancellationTokenSource? _frameRequest;
    ScanInfo? _from, _to, _seeking;
    bool _playing, _pinned, _showFind;
    string _amount = "";
    long? _target;
    string? _searchError;

    sealed class ReplayView(Timeline timeline, SpaceMap map, Button play, Button prev, Button next)
    {
        internal readonly Timeline Timeline = timeline;
        internal readonly SpaceMap Map = map;
        internal readonly Button Play = play, Previous = prev, Next = next;
        internal readonly Border Range = new(), Title = new(), Total = new(), Details = new();
        internal readonly TextBlock Status = T("", 12.5, Muted);
    }
    ReplayView? _replay;

    void ResetHistoryControls()
    {
        StopPlayback();
        _replay = null;
        _from = _to = null;
        _pinned = _showFind = false;
        _amount = "";
        _searchError = null;
        _target = null;
    }

    void SetHistoryRange(ScanInfo? start, ScanInfo end, bool replay)
    {
        _to = end;
        _from = start ?? (replay ? end : null);
        if (!replay) _pinned = false;
    }

    void UpdateTransport()
    {
        if (_replay is not { } view) return;
        string caption = _playing ? "暂停" : "播放";
        view.Play.Content = H(Icon(_playing ? "pause" : "play", 15, Accent).At(right: 7), T(caption, 12.5, Accent, true));
        view.Play.As(caption);
        var frames = Frames();
        view.Play.IsEnabled = frames.Count > 1;
        view.Previous.IsEnabled = frames.Any(x => x.End < (_seeking ?? _to)?.End);
        view.Next.IsEnabled = frames.Any(x => x.End > (_seeking ?? _to)?.End);
        view.Status.Text = _seeking == null ? "" : "正在读取记录…";
    }

    void StopPlayback()
    {
        _playing = false;
        _frameRequest?.Cancel();
        _frameRequest = null;
        _seeking = null;
        UpdateTransport();
    }

    List<ScanInfo> Frames()
    {
        var basis = _pinned ? _from : null;
        return _history.Where(x => basis == null || x == basis || basis.BlockReason(x) == null)
            .OrderBy(x => x.End).ToList();
    }

    void TogglePlayback()
    {
        if (_playing) { StopPlayback(); return; }
        var frames = Frames();
        if (frames.Count < 2) return;
        _playing = true;
        if (_showFind) { _showFind = false; Render(); }
        UpdateTransport();
        var first = frames[0];
        if (_b == null || _b.Info == frames[^1] || _b.Info.End < first.End)
            GoFrame(first, basis: first);
        else if (!_pinned && _from != first)
            GoFrame(_b.Info, basis: first);
        else QueueNextFrame();
    }

    // Prepare just one frame while the current one is visible. The next
    // minimum display period starts on commit, even on a slow disk.
    void QueueNextFrame(Snapshot? reuse = null)
    {
        if (!_playing || _screen != Screen.History || _closing) return;
        var next = Frames().FirstOrDefault(x => _b == null || x.End > _b.Info.End);
        if (next == null) { StopPlayback(); return; }
        GoFrame(next, scheduled: true, cached: reuse?.Info.Id == next.Id ? reuse : null);
    }

    void StepPlayback(int direction)
    {
        if (_screen != Screen.History || _history.Count == 0) return;
        var current = _seeking ?? _to ?? _b?.Info;
        StopPlayback();
        var frames = Frames();
        if (frames.Count == 0) return;
        int index = frames.FindIndex(x => x.Id == current?.Id);
        int target = Math.Clamp(index + direction, 0, frames.Count - 1);
        if (target == index && frames[target] == _b?.Info) return;
        GoFrame(frames[target]);
    }

    void GoFrame(ScanInfo end, bool scheduled = false, Snapshot? cached = null, ScanInfo? basis = null)
    {
        var start = basis ?? _from;
        if (start == null || start.End > end.End || start != end && start.BlockReason(end) != null)
        {
            if (_pinned) { Message("此记录早于固定起点或统计口径不兼容。可先解除固定。", true); return; }
            start = _history.Where(x => x.BlockReason(end) == null).MinBy(x => x.End) ?? end;
        }
        if (!scheduled) { _seeking = end; UpdateTransport(); }
        Run(() => LoadRange(start == end ? null : start, end, Screen.History, cached, replay: true, scheduled: scheduled));
    }


    void CompareSegment(ScanInfo a, ScanInfo b)
    {
        if (a.BlockReason(b) is { } reason) { Message(reason, true); return; }
        _pinned = false;
        Run(() => LoadRange(a, b, Screen.Changes));
    }

    FrameworkElement HistoryPage()
    {
        var controls = H(Btn("管理历史", () => Navigate(Screen.Settings), "settings", "outline", true));
        var title = PageTitle("扫描历史", controls);
        if (_history.Count == 0)
        {
            var first = V(Symbol("history", Accent, Pale, 50).Align(HorizontalAlignment.Center),
                T("这块磁盘还没有记录", 19, Ink, true).Align(HorizontalAlignment.Center).At(top: 16),
                Note("手动扫描完成后会自动保存在本机。每日记录默认关闭。").Align(HorizontalAlignment.Center).At(top: 8),
                Btn("返回磁盘概览", () => Navigate(Screen.Usage), "drive", "primary").Align(HorizontalAlignment.Center).At(top: 17));
            return V(title, Box(first, CardColor, 42));
        }
        _to ??= _b?.Info ?? _history[0];
        _from ??= _history.FirstOrDefault(x => x.BlockReason(_to) == null) ?? _to;
        var ordered = _history.OrderBy(s => s.End).ToList();
        var timeline = new Timeline(ordered, _from, _b?.Info,
            point => { StopPlayback(); GoFrame(point); }, CompareSegment);
        timeline.PreviewMouseLeftButtonDown += (_, _) => StopPlayback();
        var play = Btn(_playing ? "暂停" : "播放", TogglePlayback, _playing ? "pause" : "play", "soft", true)
            .As(_playing ? "暂停" : "播放", "Play");
        play.IsEnabled = Frames().Count > 1;
        var prev = Tool("prev", "上一份  ←", () => StepPlayback(-1));
        var next = Tool("skip", "下一份  →", () => StepPlayback(1));
        prev.IsEnabled = Frames().Any(x => x.End < _to.End);
        next.IsEnabled = Frames().Any(x => x.End > _to.End);
        var find = Btn("按剩余空间查找", () => { StopPlayback(); _showFind = !_showFind; Render(); }, "search",
            _showFind ? "soft" : "outline", true).As("按剩余空间查找", "FindBySpace");
        var map = new SpaceMap(OpenReplayTile, new TileMenu(CopyTilePath, Reveal, StopPlayback));
        var view = _replay = new(timeline, map, play, prev, next);
        bool small = HistoryLayout != 2;
        var label = small && Demo ? (FrameworkElement)Badge("模拟数据", Amber, Sand).At(left: 9) : T("  ·  卷空闲", 13, Muted);
        var playRow = Ends(H(T("磁盘时光机", 17, Ink, true), label, view.Status.At(12)),
            H(find.At(right: 13), prev, play.At(5, 0, 5), next));
        view.Range.Child = HistoryRange();
        var transport = V(playRow, _showFind ? SearchBySpace().At(top: 12) : null);
        var chart = V(timeline, Note("拖动或按 ← → 逐份回看，点击区段直接对比。图块平滑过渡，数字只取自实际扫描。", Muted, 12),
            Divider().At(top: small ? 7 : 12, bottom: small ? 7 : 12), view.Range);
        var preview = V(Ends(T("已统计文件  ·  变化相对起点", 12.5, Muted), view.Total), map.At(top: 5));
        var body = GridOf((_narrow ? -1.35 : -1.54, preview), (17, null), (-2, view.Details));
        var card = V(view.Title, body.At(top: 8));
        if (_b != null) FillPreview(_b, false);
        var list = HistoryList().At(top: 14);
        // On short displays the controls and blocks must fit together.
        if (HistoryLayout == 0 && _b != null)
            return V(Box(V(transport, Divider().At(top: 8, bottom: 5), card), CardColor, 12), Box(chart, CardColor, 13).At(top: 12), list);
        return V(small ? null : title, Box(V(transport, chart.At(top: small ? 4 : 9)), CardColor, small ? 12 : _compact ? 15 : 19),
            _b == null ? null : Box(card, CardColor, small ? 12 : 17).At(top: small ? 10 : 14), list);
    }

    FrameworkElement HistoryRange()
    {
        Button PickerFor(bool start)
        {
            var active = start ? _from! : _to!;
            return Picker((start ? "起点  " : "终点  ") + (_compact ? active.ShortStamp : active.Stamp), "calendar", menu =>
            {
                foreach (var h in _history)
                {
                    var reason = start ? h.BlockReason(_to!) : _from!.BlockReason(h);
                    menu.Add(h.Stamp + "  ·  " + Size(h.Volume.Space.Free) + (reason == null ? "" : "  ·  " + reason), () =>
                    {
                        StopPlayback();
                        if (start) { _from = h; _pinned = true; }
                        GoFrame(start ? _to! : h);
                    }, h == active, reason);
                }
            }, true).Tip(active.Stamp);
        }
        var compare = Btn("查看变化", () => CompareSegment(_from!, _to!), "trend", "primary", true);
        string? error = _from!.BlockReason(_to!);
        compare.IsEnabled = error == null;
        var pin = Choice(_pinned ? "已固定起点" : "固定起点", _pinned, () => { StopPlayback(); _pinned = !_pinned; Render(); });
        pin.IsEnabled = _history.Count > 1;
        var selectors = H(PickerFor(true), Icon("arrow", 15).At(10, 0, 10), PickerFor(false), pin.At(8));
        return V(Ends(selectors, compare), error == null || _from == _to && _history.Count > 1 ? null : Note(_history.Count == 1 ?
            "仅有一份记录，可以查看当时的占用。再扫描一次即可对比。" : error, Muted).At(top: 6));
    }

    FrameworkElement SearchBySpace()
    {
        var entry = new TextBox { Width = 112, Text = _amount, VerticalAlignment = VerticalAlignment.Center }.As("目标空闲容量，单位 GB", "TargetGB");
        entry.TextChanged += (_, _) => _amount = entry.Text;
        void Find()
        {
            _target = null;
            _searchError = null;
            if (decimal.TryParse(entry.Text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var gb) &&
                gb >= 0 && gb <= long.MaxValue / 1_000_000_000m)
                _target = (long)decimal.Round(gb * 1_000_000_000m);
            else _searchError = "请输入有效的非负容量，例如 80。";
            Render();
        }
        entry.KeyDown += (_, e) => { if (e.Key == K.Enter) { e.Handled = true; Find(); } };
        var body = V(Flow(T("以前大约还剩  ", 14, Ink, true), entry, T("GB", 14, Muted).At(8, 0, 13),
            Btn("查找起点", Find, "search", "primary", true).As("查找起点", "SearchSpace"),
            T("   终点  " + _to!.Stamp, 12.5, Muted)), _searchError == null ? null : Note(_searchError, Amber).At(top: 8));
        if (_target.HasValue)
        {
            var result = HistorySearch.Find(_history, _to, _target.Value);
            if (result.Matches.Count == 0) body.Children.Add(Note("没有更早、同容量且空闲读数有效的兼容记录。", Amber).At(top: 9));
            else
            {
                if (result.Outside) body.Children.Add(Note($"超出已记录范围。早期空闲为 {Size(result.Minimum)} ～ {Size(result.Maximum)}，最近值为 {Size(result.Matches[0].Info.Volume.Space.Free)}。", Amber).At(top: 9));
                foreach (var m in result.Matches)
                {
                    var h = m.Info;
                    var line = H(T(h.Stamp + "     ", 13, Ink), Amount(h.Volume.Space.Free, 14, Accent), T("    偏差 " + Delta(m.Difference), 13, Muted));
                    body.Children.Add(Ends(line, Btn("用作起点", () =>
                    {
                    _from = h; _pinned = true; _showFind = false; _selectedGroup = null;
                    Render();
                        GoFrame(_to);
                    }, "check", "link", true).As("用作起点", "Use:" + h.ShortStamp)).At(top: 6));
                }
            }
        }
        return Box(body, Soft, 13, 9, Clear);
    }

    void OpenReplayTile(SpaceMap.Tile tile)
    {
        StopPlayback();
        _screen = Screen.Usage;
        if (tile.Item is { } node) Run(() => UpdateBrowser(new(), node));
        else if (tile.Members > 0)
            Run(() => UpdateBrowser(new(), other: _rootItems.GetRange(tile.Start, tile.Members)));
    }

    void RefreshFrame(bool animate)
    {
        if (_replay == null || _b == null || _replay.Title.Child == null) { Render(); return; }
        _replay.Timeline.Select(_from, _b.Info, animate);
        _replay.Range.Child = HistoryRange();
        UpdateTransport();
        FillPreview(_b, animate);
    }

    void FillPreview(Snapshot s, bool animate)
    {
        var view = _replay!;
        var r = _report;
        var h = s.Info;
        view.Title.Child = Ends(Flow(T(h.Stamp, 15, Ink, true).At(right: 12), T("空闲  ", 13, Muted), Amount(h.Volume.Space.Free, 17),
            r == null ? null : T("     " + Headline(r.D) + (r.D == 0 || r.D == null ? "" : " " + Size(Math.Abs(r.D.Value))), 14, Sign(r.D), true)),
            Btn("查看占用", () => Navigate(Screen.Usage), "map", "link", true));
        view.Total.Child = Amount(h.Allocated, 13);
        view.Map.Show(s, _rootItems, r, animate);
        FillChanges();
        if (animate && SystemParameters.ClientAreaAnimation)
            view.Details.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.36, 1,
                TimeSpan.FromMilliseconds(380)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    void FillChanges()
    {
        var host = _replay!.Details;
        var r = _report;
        if (r == null)
        {
            host.Child = V(T("这是回放起点", 16, Ink, true), Note("切换到下一份记录，就能看到这段时间的目录变化与文件证据。").At(top: 8))
                .Align(HorizontalAlignment.Stretch).At(14, 0, 14);
            return;
        }
        var h = r.B.Info;

        var groups = r.Groups;
        var selected = groups.FirstOrDefault(g => g.Path == _selectedGroup) ?? groups.FirstOrDefault();
        _selectedGroup = selected?.Path;
        var ranks = V(T("主要变化", 12.5, Muted).At(bottom: 5));
        foreach (var g in groups.Take(4))
        {
            string name = DemoData.Label(h, g.Path);
            var item = Ends(T(name, 13, Ink, true), g.Net == null ? T("未计入", 12, Amber) : Amount(g.Net, 13, signed: true));
            ranks.Children.Add(Click(item, () => { _selectedGroup = g.Path; FillChanges(); }, name, selected == g ? Pale : Clear, 8, 7, true)
                .Tip(g.Path + "  ·  " + Delta(g.Net)));
        }
        if (groups.Count == 0) ranks.Children.Add(Note("无文件变化。").At(top: 6));
        var files = V(T("文件证据", 12.5, Muted).At(bottom: 5));
        if (selected != null)
        {
            foreach (var c in selected.Changes.Take(3))
            {
                string file = Format.Leaf(r.Path(c));
                var row = Ends(T(file, 13), T(c.Delta == null ? "未计入" : Delta(c.Delta), 13, Sign(c.Delta), true));
                files.Children.Add(Click(row, () => ChangeDetails(r, c), file, Clear, 3, 7, true).Tip(r.Path(c)));
            }
        }
        var label = "未解释差额  " + Delta(r.U);
        files.Children.Add(Click(Ends(T(label, 13, Amber, true), Icon("right", 14, Amber)), ReviewResidual,
            label, Sand, 8, 6, true).As("查看差额来源", "HistoryResidual").At(top: 6));
        host.Child = GridOf((-1, ranks), (14, null), (-1, files));
    }

    FrameworkElement HistoryList()
    {
        var list = V(Ends(T("全部记录", 17, Ink, true), H(T($"当前卷  {_history.Count} / {HistoryStore.Keep} 份", 13, Muted),
            HistoryLayout == 2 ? null : Btn("管理历史", () => Navigate(Screen.Settings), "settings", "outline", true).At(left: 10))).At(bottom: 6));
        foreach (var item in _history)
        {
            var date = V(T(item.Stamp, _compact ? 13 : 14, Ink, true), T($"{item.Trigger}  ·  {Duration(item.Duration)}", 12, Muted).At(top: 3));
            var status = Btn(item.GapCount > 0 ? $"部分覆盖  {item.GapCount:N0}" : "完整覆盖",
                () => Run(() => ViewCoverage(item)), "list", "muted", true);
            var view = Btn("查看占用", () => Run(() => LoadRange(_history.FirstOrDefault(x => x.BlockReason(item) == null), item, Screen.Usage)), "map", "outline", true);
            var row = GridOf((-1.5, date), (-1, V(T("空闲", 12, Muted), Amount(item.Volume.Space.Free, 14))),
                (-1, V(T("已统计", 12, Muted), Amount(item.Allocated, 14))), (0, status), (0, view.At(left: 8)));
            list.Children.Add(Divider().At(top: 7, bottom: 7));
            list.Children.Add(row.At(top: 4, bottom: 4));
        }
        if (!Demo) list.Children.Add(Note("每卷最多保留 7 份。第 8 份成功保存后，系统将移除最早一份及其标记。").At(top: 9));
        return Box(list, CardColor, 18);
    }

    async Task ViewCoverage(ScanInfo item)
    {
        var data = item == _b?.Info ? _b : item == _a?.Info ? _a :
            item.Demo ? _demo.First(s => s.Info.Id == item.Id) : await Task.Run(() => _store.Load(item));
        Coverage(data);
    }
}
