using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace DiskTrace;

public partial class MainWindow
{
    FrameworkElement Header()
    {
        FrameworkElement Nav(Screen page, string title, string icon)
        {
            bool on = _screen == page;
            string color = on ? Accent : Muted;
            var label = H(Icon(icon, 18, color).At(right: _narrow ? 5 : 8), T(title, _narrow ? 13 : 14.5, color, on));
            var button = Click(label, () => Navigate(page), title, Clear, _compact ? 3 : 6, 0).As(title, "Tab" + page);
            button.Height = _narrow ? 52 : 62;
            return V(button, new Border { Height = 3, CornerRadius = new CornerRadius(1), Background = C(on ? Blue : Clear) });
        }

        var brand = H(Logo(_narrow ? 31 : 35), T("盘迹", 19, Ink, true).At(9),
            _compact ? null : T("DiskTrace", 16, Ink, true).At(5, 1));
        var nav = H(Nav(Screen.Changes, "空间变化", "trend"), Nav(Screen.Usage, "当前占用", "map").At(_narrow ? 8 : 19),
            Nav(Screen.History, "扫描历史", "history").At(_narrow ? 8 : 19));
        var choose = Picker(Demo ? _volume.Label : _compact ? _volume.Drive : ShortTitle(_volume.Title), "drive", VolumeMenu, true)
            .As("选择磁盘", "VolumePicker").Tip(_volume.Title + "    " + (_volume.Unsupported ??
                $"卷总容量 {Exact(_volume.Space.Total)}\n空闲 {Exact(_volume.Space.Free)}"));
        Button? scan = null;
        bool welcome = _screen == Screen.Usage && _b == null && !Demo;
        if (Demo) scan = Btn("退出示例", LeaveDemo, "back", "soft", _compact).As("退出示例", "ExitDemo");
        else if (!welcome || _scan != null)
        {
            string label = _scan != null ? "扫描中" : _history.Count == 0 ? "开始扫描" : "重新扫描";
            scan = Btn(label, () => Run(() => StartScan(_volume)), "scan", "primary", _compact)
                .As(label, "Scan").Tip(_volume.Unsupported ?? "只读扫描所选磁盘  F5");
            scan.IsEnabled = CanScan;
        }
        var gear = Tool("settings", "设置与历史管理", () => Navigate(Screen.Settings), _screen == Screen.Settings ? Accent : Muted, 21)
            .As("设置与历史管理", "TabSettings");
        if (_screen == Screen.Settings) gear.Background = C(Pale);
        var date = _history.Count > 0 && !_compact && !Demo && _viewport >= 1175 ?
            V(T("上次完成", 11.5, Muted), T(_history[0].ShortStamp, 12.5, Ink, true)).Align().At(right: 14).Tip(_history[0].Stamp) : null;
        var right = H(date, choose, scan?.At(_narrow ? 6 : 10), gear.At(_narrow ? 4 : 10));
        var bar = GridOf((0, brand), (-1, nav.Align().At(_narrow ? 14 : _compact ? 23 : 42)), (0, right));
        bar.MaxWidth = 1460;
        return bar.At(_compact ? 17 : 32, 0, _compact ? 12 : 27);
    }

    static string ShortTitle(string title) => title.Length > 15 ? title[..9] + "…" + title[^5..] : title;

    void VolumeMenu(MenuItemCollection menu)
    {
        foreach (var v in _volumes)
        {
            string label = v.Title + "   ·   " + (v.Unsupported ?? $"{v.FileSystem}   {GiB(v.Space.Free)} 空闲 / {GiB(v.Space.Total)}");
            menu.Add(label, () => Run(() => SwitchVolume(v)), v.Root == _volume.Root && !Demo);
        }
        menu.Separate();
        menu.Add("刷新磁盘列表", () => Run(RefreshVolumes));
        menu.Add("多层目录图   ·   模拟数据", () => OpenDemo(Screen.Usage), Demo && _volume.Serial == 1);
        menu.Add("体验示例报告   ·   模拟数据", () => OpenDemo(Screen.Changes), Demo && _volume.Serial == 0);
    }
    void OpenDemo(Screen screen) => Run(() => SwitchVolume(
        screen == Screen.Usage ? _folderDemo.Value[0].Info.Volume : DemoData.Volume, screen));
    void LeaveDemo()
    {
        var real = _volumes.FirstOrDefault(x => x.Key == _prefs.SelectedVolume) ?? _volumes.FirstOrDefault();
        if (real != null) Run(() => SwitchVolume(real));
    }

    FrameworkElement PageTitle(string name, FrameworkElement? tail = null, string? subtitle = null)
    {
        var heading = H(Symbol("drive", Accent, Pale, 36).At(right: 11), T(name, _narrow ? 18 : 20, Ink, true),
            Demo ? Badge("模拟数据", Amber, Sand).At(10) : null);
        var row = Ends(heading, tail ?? new Border());
        if (subtitle == null) return row.At(bottom: 17);
        return V(row, Note(subtitle).At(1, 6)).At(bottom: 17);
    }

    FrameworkElement Welcome()
    {
        var s = _volume.Space;
        var header = PageTitle("磁盘概览", Btn("刷新容量", () => Run(RefreshVolumes), "refresh", "muted", true));
        var driveName = T(ShortTitle(_volume.Title), _narrow ? 16 : 20, Ink, true).Tip(_volume.Title);
        driveName.MaxWidth = _narrow ? 112 : _compact ? 145 : 195;
        var usage = V(H(driveName,
            string.IsNullOrWhiteSpace(_volume.FileSystem) ? null : Badge(_volume.FileSystem).At(10)),
            T("空闲空间", 13, Muted).At(top: _narrow ? 11 : 20),
            T(GiB(s.Free), _narrow ? 21 : _compact ? 25 : 30, Ink, true).Tip(Exact(s.Free)).At(top: 2),
            T("卷总容量  " + GiB(s.Total), 13.5, Muted).Tip(Exact(s.Total)).At(top: 6),
            H(new Ellipse { Width = 9, Height = 9, Fill = C(Blue) }.At(right: 7), T("已用  " + GiB(s.Used), 13.5, Muted).Tip(Exact(s.Used))).At(top: 7));
        var ring = Donut(s, _narrow ? 114 : _compact ? 146 : 180);
        var overview = GridOf((0, ring.At(right: _narrow ? 13 : 26)), (-1, usage.Align(HorizontalAlignment.Stretch)));
        overview.MaxWidth = 512;
        var scan = Btn("开始扫描", () => Run(() => StartScan(_volume)), "scan", "primary")
            .As("开始扫描", "Scan").Tip("只读扫描磁盘  F5");
        scan.IsEnabled = CanScan;
        scan.Padding = new Thickness(22, 11, 22, 11);
        var example = Btn("体验示例报告", () => OpenDemo(Screen.Changes), "play", "outline", _narrow).As("体验示例报告", "Demo");
        var actions = V(T(_volume.Supported ? "建立第一份磁盘记录" : "暂时无法扫描此磁盘", _narrow ? 18 : 22, Ink, true, true),
            Note(_volume.Unsupported ?? "扫描后就能看到大文件和目录分布。下次扫描时，盘迹会对比两份记录，帮你找出空间去了哪里。", Muted, 14).At(top: 12),
            Flow(scan.At(right: 9, top: 10), example.At(top: 10)).At(top: 12)).Align(HorizontalAlignment.Stretch);
        actions.MaxWidth = 415;
        var columns = GridOf((-1.08, overview), (0, Divider(true).At(_narrow ? 7 : 23, 5, _narrow ? 17 : 35, 5)), (-1, actions));
        var card = Box(V(columns.At(bottom: _narrow ? 15 : 23), Divider(), DeviceStrip(_volume).At(top: 10)), CardColor, 0);
        card.Padding = _narrow ? new Thickness(16, 16, 16, 9) : new Thickness(28, 24, 28, 12);
        var previewHeader = Ends(T("用示例试一试", 17, Ink, true), T("以下为模拟数据", 12.5, Muted)).At(top: 25, bottom: 13);

        FrameworkElement Preview(Screen screen, string title, string caption, FrameworkElement chart)
        {
            var body = V(chart.At(bottom: 16), H(T(title, 16, Ink, true), Icon("right", 15, Accent).At(6, 2)),
                Note(caption).At(top: 6));
            var b = Click(body, () => OpenDemo(screen), "查看示例 · " + title, CardColor, _narrow ? 14 : 20, 18, true)
                .As("查看示例 · " + title, "Preview:" + screen);
            return Box(b, CardColor, 1);
        }
        var map = Preview(Screen.Usage, "查看多层目录图", "放大文件夹，查看每层占用和完整清单。", MiniMap());
        var diff = Preview(Screen.Changes, "查找增长来源", "从目录增减追到具体文件。", MiniBars());
        var hist = Preview(Screen.History, "回放磁盘历史", "按记得的空闲容量找回起点。", MiniHistory());
        int space = _compact ? 10 : 16;
        var cards = GridOf((-1, map), (space, null), (-1, diff), (space, null), (-1, hist));
        var privacy = GridOf((0, Icon("shield", 20, Teal).At(right: 10)),
            (-1, V(Note("只读扫描，不读取文件正文。路径、文件标识、大小和时间仅保存在本机。", Muted),
                PathText(_store.Location).At(top: 4))),
            (0, Btn("历史设置", () => Navigate(Screen.Settings), "settings", "link", true).At(10)));
        return V(header, card, privacy.At(2, 14, 0, 1), previewHeader, cards);
    }

    static FrameworkElement Donut(Space s, double size)
    {
        var ring = new Grid { Width = size, Height = size };
        double width = size * .105;
        ring.Children.Add(new Ellipse { Stroke = C("#E9EFFC"), StrokeThickness = width });
        if (s.Valid)
        {
            double f = s.Used!.Value / (double)s.Total!.Value;
            if (f >= 1) ring.Children.Add(new Ellipse { Stroke = C(Blue), StrokeThickness = width });
            else if (f > 0)
            {
                double r = (size - width) / 2, mid = size / 2, a = f * 2 * Math.PI;
                var fig = new PathFigure { StartPoint = new Point(mid, width / 2) };
                fig.Segments.Add(new ArcSegment(new Point(mid + Math.Sin(a) * r, mid - Math.Cos(a) * r),
                    new System.Windows.Size(r, r), 0, f > .5, SweepDirection.Clockwise, true));
                ring.Children.Add(new ShapePath
                {
                    Data = new PathGeometry([fig]), Stroke = new LinearGradientBrush(C("#3158D8").Color, C("#628DFA").Color, 65),
                    StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                });
            }
            ring.Children.Add(V(T(f.ToString("0.#%"), size * .145, Ink, true).Align(HorizontalAlignment.Center),
                T("已使用", 13, Muted).Align(HorizontalAlignment.Center)).Align(HorizontalAlignment.Center));
        }
        else ring.Children.Add(T("读数未知", 14, Muted).Align(HorizontalAlignment.Center));
        return ring;
    }

    FrameworkElement MiniMap()
    {
        Border Tile(string color, string label) => Box(T(label, 12.5, White, true).Align(HorizontalAlignment.Center), color, 0, 5, Clear);
        var right = V(new Border { Height = 30, Child = Tile("#758BE2", "") },
            new Border { Height = 23, Child = GridOf((-1, Tile("#9077CE", "")), (3, null), (-1.5, Tile("#81A4EB", ""))) }.At(top: 3));
        var sample = _folderDemo.Value[0];
        long x = sample.Folders[sample.FindFolder("创作素材")].Allocated;
        long y = sample.Folders[sample.FindFolder("项目工作区")].Allocated;
        return GridOf((-x, Tile("#4270DE", Size(x))), (3, null), (-y, Tile("#199F9C", Size(y))), (3, null),
            (-(sample.Info.Allocated - x - y), right));
    }

    static FrameworkElement MiniBars()
    {
        Grid Bar(double width, string amount, bool neg = false) => Ends(Meter(width, neg ? "#1DA892" : "#527BF0", 9).At(right: 14),
            T(amount, 12.5, neg ? Teal : Accent, true));
        var bars = V(Bar(1, "+12 GB"), Bar(.5, "+6 GB").At(top: 3), Bar(.25, "−3 GB", true).At(top: 3));
        bars.Height = 56;
        return bars;
    }

    static FrameworkElement MiniHistory()
    {
        var canvas = new Canvas { Height = 56, ClipToBounds = true };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth;
            Point[] pt = [new(9, 34), new(w * .58, 20), new(w - 9, 45)];
            var chart = new Polyline { Points = new PointCollection(pt), StrokeThickness = 2.5, Stroke = C(Blue), StrokeDashArray = new([3, 2]) };
            canvas.Children.Add(chart);
            for (int k = 0; k < pt.Length; k++)
            {
                var dot = new Ellipse { Height = 9, Width = 9, Fill = C(CardColor), Stroke = C(Blue), StrokeThickness = 2.5 };
                Canvas.SetLeft(dot, pt[k].X - 4.5); Canvas.SetTop(dot, pt[k].Y - 4.5);
                canvas.Children.Add(dot);
                var label = T(new[] { "76 GB", "82 GB", "62 GB" }[k], 12, Accent, true);
                Canvas.SetLeft(label, k == 0 ? 0 : k == 1 ? pt[k].X - 15 : w - 40); Canvas.SetTop(label, pt[k].Y - 21);
                canvas.Children.Add(label);
            }
        };
        return canvas;
    }

    FrameworkElement NoComparison()
    {
        var first = _b != null;
        return V(PageTitle("空间变化"),
            Box(V(Symbol("trend", Accent, Pale, 52).Align(HorizontalAlignment.Center),
                T(first ? "还需要一次扫描才能计算变化" : "先建立一份磁盘记录", 22, Ink, true).Align(HorizontalAlignment.Center).At(top: 17),
                Note(first ? "可以先查看这份记录的占用和最近修改的文件，或从历史中选择两次扫描。" :
                    "第一次扫描显示当前占用，下次扫描就能比较文件前后的大小。").Align(HorizontalAlignment.Center).At(top: 10),
                H(Btn(first ? "查看当前占用" : "查看磁盘概览", () => Navigate(Screen.Usage), "map", "primary"),
                    Btn(_history.Count > 1 ? "选择历史记录" : "体验示例报告", () =>
                    { if (_history.Count > 1) Navigate(Screen.History); else OpenDemo(Screen.Changes); }, "history").At(10))
                    .Align(HorizontalAlignment.Center).At(top: 24)), CardColor, 52));
    }
}
