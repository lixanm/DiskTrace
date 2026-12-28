using System.Windows.Automation;

namespace DiskTrace;

public partial class MainWindow
{
    string? _selectedGroup;
    ChangeFilter _filter;
    bool _gapOpen;
    int _groupPage, _evidencePage;
    const int RowsPerPage = 7;
    List<Contribution>? _filtered;

    void ResetReport()
    {
        _selectedGroup = null;
        _filter = ChangeFilter.All;
        _filtered = null;
        _gapOpen = _report is { U: not null and not 0 } report && !report.Groups.Any(x => x.Net != null);
        _groupPage = _evidencePage = 0;
    }

    static readonly string[] FilterNames = ["全部", "只看增加", "只看减少", "路径变化", "不可比", "待调查", "已知"];
    void SetFilter(ChangeFilter filter)
    {
        _filter = filter;
        _filtered = null;
        _groupPage = _evidencePage = 0;
        _gapOpen = false;
        _selectedGroup = null;
        Render();
    }

    void SetGroup(string path)
    {
        _gapOpen = false;
        _selectedGroup = path;
        _evidencePage = 0;
        Render();
    }

    static string Headline(long? d) => d switch
    {
        > 0 => "空闲空间减少", < 0 => "空闲空间增加", 0 => "空闲空间未变", _ => "卷读数不可比"
    };

    FrameworkElement RangePicker()
    {
        var a = _a!.Info; var b = _b!.Info;
        var left = a.End.ToLocalTime(); var right = b.End.ToLocalTime();
        string title = left.Year != right.Year ? $"{left:yy-MM-dd HH:mm} → {right:yy-MM-dd HH:mm}"
            : a.Stamp == b.Stamp ? $"{left:HH:mm:ss.fff} → {right:HH:mm:ss.fff}"
            : a.ShortStamp == b.ShortStamp ? $"{left:MM-dd HH:mm:ss} → {right:HH:mm:ss}"
            : $"{a.ShortStamp}   →   {b.ShortStamp}";
        return Picker(title, "calendar", menu =>
        {
            foreach (var x in _history.Where(x => x.BlockReason(b) == null))
            {
                var start = x;
                menu.Add($"{x.Stamp}  →  {b.Stamp}", () => Run(() => LoadRange(start, b, Screen.Changes)), a.Id == x.Id);
            }
            menu.Separate();
            menu.Add("在历史中选择起点和终点", () => Navigate(Screen.History));
        }, _compact).Tip(a.Stamp + "  →  " + b.Stamp).As("选择时间范围", "Range");
    }

    FrameworkElement ReportPage()
    {
        var r = _report!;
        var header = PageTitle(_narrow ? _volume.Drive + "  空间变化" : ShortTitle(_volume.Title) + "  ·  空间变化", RangePicker());
        var notice = IsOld ? Hint("历史对比 · 终点为 " + r.B.Info.Stamp, false,
            Btn("回到最新", () => Run(() => DefaultView()), "refresh", "link", true)).At(bottom: 12) : null;
        var alerts = r.Reason != null ? Hint(r.Reason, true).At(bottom: 12) : null;
        if (_gapOpen) return V(header, notice, Bill(r).At(bottom: 14), Equation(r));
        return V(header, notice, Bill(r).At(bottom: 14), alerts, ReportBody(r),
            Ends(Note($"截至扫描结束  {r.B.Info.Stamp}     ·     {r.Comparable:N0} 个可比对象     ·     {r.Unknown:N0} 个不可比"),
                Btn($"查看覆盖清单  {r.A.Gaps.Count + r.B.Gaps.Count:N0}", () => Coverage(r.A, r.B), "list", "muted", true)).At(1, 10));
    }

    FrameworkElement Bill(Report r)
    {
        var a = r.A.Info; var b = r.B.Info;
        var headline = V(Flow(T(Headline(r.D), _compact ? 17 : 20, Ink, true).At(right: 10),
                r.D is not null and not 0 ? Amount(Math.Abs(r.D.Value), _compact ? 29 : 35) : null),
            H(Icon("drive", 16).At(right: 8), T(Size(a.Volume.Space.Free), 14, Muted),
                Icon("arrow", 15, Faint).At(9, 2, 9), T(Size(b.Volume.Space.Free), 14, Muted)).At(top: 7))
            .Align(HorizontalAlignment.Stretch).At(5, 0, 14);
        FrameworkElement Metric(string label, long? value, bool gain)
        {
            var color = gain ? Accent : Teal;
            return V(H(Icon(gain ? "plus" : "minus", 15, color).At(right: 4), T(label, 13, Muted)).Align(HorizontalAlignment.Center),
                Amount(value, _compact ? 21 : 25, color).Align(HorizontalAlignment.Center).At(top: 3))
                .Align(HorizontalAlignment.Stretch);
        }
        var both = GridOf((-1, Metric("文件增加", r.G, true)), (-1, Metric("文件减少", r.L, false)));
        var net = V(both, GridOf((-1, Divider().Align(HorizontalAlignment.Stretch)), (0, H(T("可比文件净变化  ", 12.5, Muted),
            Amount(r.N, 13, Ink, true)).At(10, 0, 10)), (-1, Divider().Align(HorizontalAlignment.Stretch))).At(12, 6, 12));
        var gap = Click(V(H(T("未解释差额", 13, Amber), Icon("info", 15, Amber).At(5)).Align(HorizontalAlignment.Center),
            Amount(r.U, _compact ? 20 : 24, Amber, true).Align(HorizontalAlignment.Center).At(top: 3)),
            () => { _gapOpen = !_gapOpen; Render(); }, "未解释差额", Sand, 10, 13).As("未解释差额", "Residual");
        gap.BorderBrush = C(_gapOpen ? Amber : Sand); gap.BorderThickness = new Thickness(1);
        var equation = GridOf((-2.25, net.Align(HorizontalAlignment.Stretch).At(13, 0, 12)), (-1, gap));
        FrameworkElement body = _viewport < 790 ? V(headline, Divider().At(top: 13, bottom: 12), equation)
            : GridOf((-1, headline), (0, Divider(true).At(0, 5, 0, 5)), (-1.7, equation));
        return Box(body, CardColor, _compact ? 17 : 21);
    }

    FrameworkElement ReportBody(Report r)
    {
        var groups = _filtered ??= r.Filter(_filter, _known);
        var selected = groups.FirstOrDefault(g => g.Path == _selectedGroup) ?? groups.FirstOrDefault();
        _selectedGroup = selected?.Path;
        _groupPage = Math.Min(_groupPage, Math.Max(0, (groups.Count - 1) / RowsPerPage));
        var picker = Picker(FilterNames[(int)_filter], "filter", menu =>
        {
            foreach (var f in Enum.GetValues<ChangeFilter>()) menu.Add(FilterNames[(int)f], () => SetFilter(f), _filter == f);
        }, true).As("筛选变化", "Filter");
        long known = r.Known(_known);
        var filters = Flow(Choice("全部", _filter == ChangeFilter.All, () => SetFilter(ChangeFilter.All)),
            Choice("待调查 " + Size(r.G - known), _filter == ChangeFilter.Pending, () => SetFilter(ChangeFilter.Pending)).As("待调查", "Pending"),
            Choice("已知 " + Size(r.G.HasValue ? known : null), _filter == ChangeFilter.Known, () => SetFilter(ChangeFilter.Known)).As("已知", "Known"));
        var rows = V();
        long max = groups.Count == 0 ? 0 : groups.Max(g => Math.Abs(g.Net ?? 0));
        foreach (var g in groups.Skip(_groupPage * RowsPerPage).Take(RowsPerPage))
        {
            string label = DemoData.Label(r.B.Info, g.Path);
            bool active = !_gapOpen && selected == g;
            var desc = g.Net == null ? $"{g.Unknown:N0} 项未计入" :
                g.Net == 0 && g.Gain == 0 && g.Loss == 0 ? (g.Changes.All(c => c.HasPathChange) ? "路径变化" : "含零占用变动") :
                $"{g.Changes.Count:N0} 项变动";
            if (g.Net.HasValue && g.Unknown > 0) desc += $" · {g.Unknown:N0} 项未计入";
            string shortPath = g.Path.Length == 0 ? r.B.Info.Volume.Drive : Format.Parent(g.Path);
            var labelColumn = V(T(label, 14.5, Ink, true), T(desc + (shortPath == "" || Demo ? "" : "  ·  " + shortPath), 12, Muted).At(top: 3));
            var line = GridOf((4, new Border { Background = C(active ? Blue : Clear), CornerRadius = new CornerRadius(2) }.At(0, 1, 0, 1)),
                (-1.17, labelColumn.At(left: 10, right: 12)),
                (-1, g.Net is { } n ? Meter(max == 0 ? 0 : Math.Abs(n) / (double)max, n < 0 ? "#1AAA95" : "#537CF0", 9, n < 0) : null),
                (100, g.Net == null ? T("未计入", 13, Amber, true).Align(HorizontalAlignment.Right) :
                    Amount(g.Net, 15, signed: true).Align(HorizontalAlignment.Right)),
                (0, Icon("right", 15, active ? Accent : Faint).At(8, 0, 5)));
            var row = Click(line, () => SetGroup(g.Path), label + " " + Delta(g.Net), active ? Pale : Clear, 2, 11, true)
                .Tip(r.B.Info.Volume.Root + g.Path).As(label + "  " + Delta(g.Net), "Group:" + g.Path);
            rows.Children.Add(row);
        }
        ArrowNavigation(rows);
        if (groups.Count == 0) rows.Children.Add(Note(_filter == ChangeFilter.All ? "没有观测到文件变化。" :
            _filter == ChangeFilter.Known ? "还没有标为已知的增长。" : "这个筛选条件下没有变化。").Align(HorizontalAlignment.Center).At(top: 45, bottom: 45));
        long? subtotal = groups.Any(g => g.Net.HasValue) ? groups.Sum(g => g.Net ?? 0) : null;
        var foot = Ends(T($"{FilterNames[(int)_filter]}  ·  {groups.Count:N0} 个目录   " + (subtotal.HasValue ? "小计 " + Delta(subtotal) : "无可比金额"),
            12.5, Muted), groups.Count > RowsPerPage ? Pager(groups.Count, _groupPage, RowsPerPage, i => { _groupPage = i; _selectedGroup = groups[i * RowsPerPage].Path; _evidencePage = 0; Render(); }) : new Border());
        var list = Box(V(Ends(T("主要变化", 17, Ink, true), picker).At(8, 4, 7, 9), filters.At(1, 0, 0, 9),
            Divider().At(8, 0, 8, 5), rows, Divider().At(8, 6, 8, 8), foot.At(8, 3, 8, 6)), CardColor, 12);
        var detail = selected == null ? Box(V(T("文件证据", 17, Ink, true), Note(_filter == ChangeFilter.All ?
                "这两次记录没有可展示的文件变化。可查看扫描覆盖清单或点击上方差额查看计算过程。" :
                "选择其他筛选条件查看文件。").At(top: 12),
                Btn("查看覆盖清单", () => Coverage(r.A, r.B), "list", "soft").Align().At(top: 14)).At(3, 4, 3, 4))
            : Evidence(r, selected);
        return _narrow ? V(list, detail.At(top: 13)) : GridOf((-1.32, list), (16, null), (-1, detail));
    }

}
