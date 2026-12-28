namespace DiskTrace;

public partial class MainWindow
{
    // Demo values follow the product fixtures (decimal GB). For real disks the
    // binary scale is initially shown and its unit is labelled unambiguously.
    bool? _useBinary;
    bool Binary => _useBinary ?? !Demo;
    string Occupied(long? amount) => Occupancy(amount, Binary);
    string Capacity(long? amount) => Binary ? GiB(amount) : GB(amount);

    Button UnitSwitch()
    {
        var toggle = Btn(Binary ? "GiB" : "GB", () =>
        {
            _useBinary = !Binary;
            Render();
        }, style: "outline", small: true);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        return toggle.As("切换容量单位", "CapacityUnit").Tip(Binary ?
            "当前为二进制单位。点击切换到十进制 GB。" : "当前为十进制单位。点击切换到二进制 GiB。");
    }

    Button CapacityButton(Volume volume, ScanInfo? info = null) =>
        Btn("容量明细", () => ShowCapacity(volume, info), "info", "link", true)
            .As("容量明细", "CapacityDetails").Tip("整块磁盘、卷、已用与空闲的精确字节数");

    internal FrameworkElement CapacityPanel(Volume v, ScanInfo? scan, DateTimeOffset? at = null)
    {
        var space = v.Space;
        var disk = v.Layout;
        bool demo = v.GuidPath == DemoData.DemoKey;
        var title = Ends(T(v.Title, 19, Ink, true, true), Badge(demo ? "模拟数据" : scan != null ? "扫描时" : "本机读数"));
        string sampling = scan != null ? $"采样时间  {scan.Sample.ToLocalTime():yyyy-MM-dd HH:mm:ss}" :
            at.HasValue ? $"刷新时间  {at.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "当前磁盘概览";
        var lines = V(title, Note(sampling).At(top: 5));
        void Row(string label, long? bytes, string color = Ink)
        {
            var value = V(T(Bytes(bytes), 16, color, true, true),
                bytes.HasValue ? T($"{GiB(bytes)}    /    {GB(bytes)}", 13, Muted, false, true).At(top: 3) : null);
            lines.Children.Add(Divider().At(top: 10, bottom: 9));
            lines.Children.Add(GridOf((172, T(label, 14, Ink, true)), (-1, value)));
        }
        if (!demo)
        {
            if (disk is { DiskBytes: not null }) Row($"整块磁盘 {disk.Number}", disk.DiskBytes);
            if (disk != null) Row($"{v.Drive} 所在磁盘区段", disk.ExtentBytes);
            if (disk?.DiskBytes == null)
                lines.Children.Add(Note("没有取得单一磁盘的完整容量。下方只显示可核实的读数。", Amber).At(top: 9));
        }
        Row($"{v.Drive} 卷总容量", space.Total, Accent);
        Row($"{v.Drive} 已用", space.Used);
        Row($"{v.Drive} 空闲", space.Free, Teal);
        if (space.Valid)
            lines.Children.Add(Box(Note($"已用 + 空闲 = 卷总容量     ·     {Portion(space.Used, space.Total!.Value)} 已用", Accent), Pale, 10, 7, Clear).At(top: 10));
        if (scan != null)
        {
            Row("已统计文件占用", scan.Allocated);
            Row(scan.Unlisted < 0 ? "测量差异" : "卷内未列出部分", scan.Unlisted, Amber);
        }
        lines.Children.Add(Note("整块磁盘还可能包含其他分区和未分配空间。文件系统按分配单元统计卷容量，卷内已用包含系统元数据和受保护区域。").At(top: 12));
        lines.Children.Add(Note("1 GiB = 1,073,741,824 字节     ·     1 GB = 1,000,000,000 字节。换算值显示三位小数，精确计量以字节为准。", Muted, 12.5).At(top: 6));
        return lines;
    }

    void ShowCapacity(Volume volume, ScanInfo? scan)
    {
        var dialog = Dialog("容量明细", 654);
        var panel = new Border { Child = CapacityPanel(volume, scan) };
        var status = Note("", Amber);
        var refresh = Btn("刷新本机容量", () => { }, "refresh", "outline", true);
        var original = Btn("回到扫描时", () =>
        {
            panel.Child = CapacityPanel(volume, scan);
            status.Text = "";
        }, "clock", "link", true);
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = original.IsEnabled = false;
            status.Text = "正在核对卷身份和容量…";
            try
            {
                var current = await Task.Run(() => Volumes.Verify(volume));
                panel.Child = CapacityPanel(current, null, DateTimeOffset.Now);
                status.Text = "";
                if (scan == null && _volume.Key == current.Key)
                {
                    _volume = current;
                    int i = _volumes.FindIndex(v => v.Key == current.Key);
                    if (i >= 0) _volumes[i] = current;
                }
            }
            catch (Exception e) { status.Text = ErrorText(e); }
            finally { refresh.IsEnabled = original.IsEnabled = true; }
        };
        bool canRead = volume.Supported && volume.GuidPath != DemoData.DemoKey;
        var controls = H(canRead && scan != null ? original.At(right: 7) : null, canRead ? refresh : null,
            Btn("关闭", dialog.Close, style: "primary", small: true).At(left: 12)).Align(HorizontalAlignment.Right);
        DialogContent(dialog, V(panel, status.At(top: 6), controls.At(top: 11)));
        dialog.ShowDialog();
        if (scan == null) Render();
    }

    FrameworkElement DeviceStrip(Volume v)
    {
        var disk = v.Layout;
        var content = disk?.DiskBytes is { } total
            ? Flow(Icon("drive", 20, Accent).At(right: 8), T($"整块磁盘 {disk.Number}    ", 13, Muted),
                T(GiB(total), 15, Ink, true), T("   /   " + GB(total), 13, Muted),
                !_compact ? T("      " + Bytes(total), 13, Muted) : null)
            : Flow(Icon("drive", 20, Accent).At(right: 8), T($"{v.Drive} 卷总容量    ", 13, Muted), T(Bytes(v.Space.Total), 14, Ink, true));
        return Ends(content, CapacityButton(v));
    }

    FrameworkElement UsageSummary(Snapshot s)
    {
        var info = s.Info;
        var v = info.Volume;
        var space = v.Space;
        var layout = v.Layout;
        FrameworkElement Metric(string label, long? bytes, string color = Ink) =>
            V(T(label, 12.5, Muted), T(Capacity(bytes), _narrow ? 15 : 18, color, true).At(top: 2),
                !Demo && !_compact && bytes.HasValue ? T(Bytes(bytes), 12, Muted).At(top: 1) : null)
                .Tip(Exact(bytes)).Align(HorizontalAlignment.Stretch);
        var summary = GridOf((layout?.DiskBytes is null ? 0 : -1.15, layout?.DiskBytes is null ? null :
                Metric($"整块磁盘 {layout.Number}", layout.DiskBytes)),
            (-1, Metric(v.Drive + " 卷总容量", space.Total)), (-1, Metric(v.Drive + " 已用", space.Used, Accent)),
            (-1, Metric(v.Drive + " 空闲", space.Free, Teal)), (0, UnitSwitch()), (0, CapacityButton(v, info).At(left: 6)));
        var covered = Btn($"覆盖清单  {info.GapCount:N0}", () => Coverage(s), "list", "link", true);
        var line = Flow(T("已统计文件  ", 12.5, Muted), T(Occupied(info.Allocated), 13, Ink, true).Tip(Exact(info.Allocated)),
            T("      " + (info.Unlisted < 0 ? "测量差异  " : "未列出部分  "), 12.5, Muted),
            T(Occupied(info.Unlisted), 13, info.Unlisted < 0 ? Amber : Ink, true).Tip(Exact(info.Unlisted)),
            Tool("info", "未列出部分的计算说明", () => Message("卷已用减去去重后的文件分配量。未读区域、系统元数据和扫描期间的写入都可能造成差异。树图只包括已统计文件。"), Muted, 15));
        var controls = Ends(line, H(space.Valid ? T(Portion(space.Used, space.Total!.Value) + " 已用", 12.5, Muted).At(right: 8) : null, covered));
        var panel = V(summary, space.Valid ? Meter(space.Used!.Value / (double)space.Total!.Value, Blue, 7).At(top: 8, bottom: 2)
            : Note("无法取得同口径卷容量，保留可读取的文件数据。", Amber).At(top: 6), controls);
        var card = Box(panel, CardColor, 0);
        card.Padding = new Thickness(_compact ? 13 : 18, 10, 10, 4);
        return card;
    }
}
