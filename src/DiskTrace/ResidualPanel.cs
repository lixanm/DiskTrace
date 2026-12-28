namespace DiskTrace;

public partial class MainWindow
{
    void ReviewResidual()
    {
        StopPlayback();
        if (_report == null) return;
        _screen = Screen.Changes;
        _gapOpen = true;
        Render(true);
    }

    FrameworkElement Equation(Report r)
    {
        var tools = H(Btn("返回文件证据", () => { _gapOpen = false; Render(); }, "back", "link", true)
            .As("返回文件证据", "CloseResidual"));
        var header = Ends(H(Symbol("info", Amber, Sand, 30).At(right: 9), T("差额来源", 18, Ink, true)), tools);
        var a = r.A.Info;
        var b = r.B.Info;
        var coverage = Btn($"查看覆盖清单  ·  {a.GapCount + b.GapCount:N0} 项", () => Coverage(r.A, r.B), "list", "soft", true);
        if (r.Residual is not { } d)
            return Box(V(header, Note(r.Reason ?? "缺少可比较的读数，无法计算差额。", Amber, 14).At(top: 14),
                PairLine("卷占用变化", Delta(r.D)), PairLine("减去文件净变化", Delta(r.N)),
                PairLine("未解释差额", "未知", Amber), coverage.Align().At(top: 10)));

        string verdict = r.U switch
        {
            < 0 => $"可比文件净变化比卷占用变化多 {Size(-r.U)}，差额保留负号。",
            > 0 => $"卷占用变化比可比文件净变化多 {Size(r.U)}。",
            _ => "两项读数相抵，仍需留意扫描覆盖范围。"
        };
        var formula = Flow(T("卷占用变化  ", 13, Muted), Amount(r.D, 14, Ink, true),
            T("   减去文件净变化  ", 13, Muted), Amount(r.N, 14, Ink, true),
            T("   =   未解释差额  ", 13, Amber), Amount(r.U, 15, Amber, true)).At(top: 11);
        var exact = Note($"{Bytes(r.D)}  −  ({Bytes(r.N)})  =  {Bytes(r.U)}", Muted, 12.5).At(top: 4);

        var bridge = V(T("按来源核对", 16, Ink, true), Note(verdict).At(top: 5, bottom: 7));
        FrameworkElement LineItem(string label, long? start, long? end, long? change, string? text = null)
        {
            var value = change.HasValue ? Amount(change, 15, signed: true) : T("缺少读数", 12.5, Muted);
            var hint = text ?? $"{Size(start)}  →  {Size(end)}";
            var row = V(Ends(T(label, 14, Ink, true), value), Note(hint, Muted, 12.5).At(top: 2));
            if (change.HasValue) row.Tip($"起点  {Bytes(start)}\n终点  {Bytes(end)}\n差值  {Bytes(change)}");
            return row.At(top: 7, bottom: 5);
        }
        bridge.Children.Add(LineItem("不可比文件的统计差", d.ObservedAtStart, d.ObservedAtEnd, d.Scope,
            d.ChangedScope == 0 ? "没有对象造成两次统计金额的差异。" :
            $"{d.ChangedScope:N0} 个对象影响已统计量，无法判定真实增减。"));
        bridge.Children.Add(Divider().At(top: 5, bottom: 4));
        bridge.Children.Add(LineItem("未列出部分的变化", a.Unlisted, b.Unlisted, d.Unlisted,
            $"卷已用减去已统计文件，{Size(a.Unlisted)} → {Size(b.Unlisted)}。"));
        var breakdown = V();
        if (d.Archives.HasValue)
            breakdown.Children.Add(LineItem("盘迹历史文件", a.Observations?.ArchiveBytes, b.Observations?.ArchiveBytes, d.Archives));
        if (d.Reserved.HasValue)
            breakdown.Children.Add(LineItem("Windows 保留空间", a.Volume.Space.Reserved, b.Volume.Space.Reserved, d.Reserved));
        if (breakdown.Children.Count > 0)
        {
            breakdown.Children.Insert(0, Note("其中，可单独核实的项目", Muted, 12.5));
            bridge.Children.Add(Box(breakdown, Soft, 11, 8, Clear).At(top: 4));
        }
        var remainder = V(Ends(T("仍无法定位", 14, Amber, true), Amount(d.Remaining, 17, Amber, true)),
            Note(Bytes(d.Remaining), Amber, 12.5).At(top: 2)).As("仍无法定位", "Unassigned");
        bridge.Children.Add(Box(remainder, Sand, 12, 9, Clear).At(top: 10));
        bridge.Children.Add(Note(d.Remaining == 0 ? "各项净额相抵，仍可能有大小相等、方向相反的变化。" :
            "缺少独立读数的部分，无法分摊给受保护目录、系统元数据或某个程序。", Muted, 12.5).At(top: 8));

        var clues = V(T("两次扫描的证据", 16, Ink, true));
        if (d.RetainedArchives(_state.Records) is { } hint)
        {
            var title = Ends(T("历史写入线索", 14, Accent, true), Amount(hint.Bytes, 15, Accent));
            var detail = $"两次采样间写入的 {hint.Files} 份历史仍在本卷。若期间没有清理、轮换或改写，按现在的占用估算，余下约 {Delta(d.Remaining - hint.Bytes)}。";
            clues.Children.Add(Box(V(title, Note(detail, Muted, 12.5).At(top: 4),
                Note("旧记录缺少历史文件的同期读数，估算值未计入对账。", Muted, 12).At(top: 3)), Pale, 11, 9, Clear).At(top: 10));
        }
        else if (d.Archives == null && d.Reserved == null)
            clues.Children.Add(Note("记录中缺少历史文件占用和系统保留空间的同期读数。").At(top: 7));
        var gapText = d.OnlyAtStart + d.OnlyAtEnd == 0
            ? d.CommonGaps == 0 ? "两次均未记录跳过项。" : $"两次跳过的 {d.CommonGaps:N0} 项路径和原因相同，内部占用仍可能变化。"
            : $"两次相同 {d.CommonGaps:N0} 项，仅起点跳过 {d.OnlyAtStart:N0} 项，仅终点跳过 {d.OnlyAtEnd:N0} 项。";
        clues.Children.Add(Note(gapText).At(top: 9));
        if (d.Reasons.Count > 0)
        {
            var causes = V();
            foreach (var reason in d.Reasons.Take(3))
            {
                var row = Ends(T(reason.Reason, 12.5, Accent), H(T($"{reason.Start:N0} → {reason.End:N0} 项", 12.5, Muted),
                    Icon("right", 13, Muted).At(left: 5)));
                causes.Children.Add(Click(row, () => Coverage(reason.Reason, null, r.A, r.B), reason.Reason, Soft, 8, 4, true)
                    .As(reason.Reason, "Reason:" + reason.Reason).Tip("查看路径  ·  " + reason.Reason).At(top: 3));
            }
            clues.Children.Add(causes.At(top: 3));
        }
        if (d.WithoutReading > 0)
            clues.Children.Add(Note($"{d.WithoutReading:N0} 个不可比对象两端均无可用分配量，其中 {d.SameLength:N0} 个逻辑大小相同。").At(top: 5));
        if (d.LargestUnread is { } unread)
        {
            string path = r.Path(unread);
            var lengths = $"{Size(r.A.File(unread.Old).Length)} → {Size(r.B.File(unread.New).Length)}";
            var content = Ends(T(Format.Leaf(path), 13, Accent, true), T("逻辑大小  " + lengths, 12.5, Muted));
            clues.Children.Add(Click(content, () => ChangeDetails(r, unread), path, Soft, 8, 5, true)
                .Tip(path + "\n两端都缺少分配量的对象中，终点逻辑大小最大的一项。").At(top: 4));
        }
        if (d.Largest.Count != 0)
        {
            clues.Children.Add(T("影响统计差的对象", 13, Ink, true).At(top: 11, bottom: 3));
            foreach (var x in d.Largest)
            {
                string path = r.Path(x.Item);
                var caption = Ends(T(Format.Leaf(path), 13, Accent, true), Amount(x.Balance, 13, signed: true));
                var item = V(caption, T(x.Item.Reason ?? "不可比", 12, Muted));
                clues.Children.Add(Click(item, () => ChangeDetails(r, x.Item), path, Soft, 8, 5, true)
                    .Tip(path + "\n" + x.Item.Reason).At(top: 3));
            }
        }
        var actions = Flow(coverage.At(right: 8), d.OnlyAtStart + d.OnlyAtEnd > 0 ?
            Btn($"只看差异  {d.OnlyAtStart + d.OnlyAtEnd:N0}", () => Coverage(null, d, r.A, r.B),
                "list", "link", true).As("只看覆盖差异", "ChangedGaps") : null, r.Unknown > 0 ?
            Btn($"只看不可比  {r.Unknown:N0}", () => { SetFilter(ChangeFilter.Unknown); _scroller.ScrollToHome(); },
                "filter", "link", true).As("只看不可比", "ResidualObjects") : null);
        clues.Children.Add(actions.At(top: 10));
        if (d.FileTableChange.HasValue || d.BlockedListingChange.HasValue)
        {
            bridge.Children.Add(Divider().At(top: 12, bottom: 10));
            bridge.Children.Add(T("辅助读数", 14, Ink, true));
            if (d.BlockedListingChange is { } change)
            {
                var x = a.Observations!.BlockedFiles!;
                var y = b.Observations!.BlockedFiles!;
                bridge.Children.Add(LineItem($"受限文件的目录读数  ·  {x.Count:N0} 个", x.Bytes, y.Bytes, change));
            }
            if (d.FileTableChange.HasValue)
                bridge.Children.Add(LineItem("NTFS 主文件表长度", a.Observations?.FileTableLength, b.Observations?.FileTableLength, d.FileTableChange));
            bridge.Children.Add(Note("目录中的缓存值可能滞后，表长度也不能直接换算成占用。以上读数只供排查。", Muted, 12.5));
        }
        clues.Children.Add(Divider().At(top: 12, bottom: 10));
        FrameworkElement Sample(string label, ScanInfo info)
        {
            var drift = info.Observations?.Drift(info.Volume.Space);
            var length = info.Duration > TimeSpan.Zero ? "  ·  " + Duration(info.Duration) : "";
            var line = Ends(T($"{label}  {info.Sample.ToLocalTime():MM-dd HH:mm:ss}{length}", 12.5, Muted),
                drift.HasValue ? Amount(drift, 13, signed: true) : T("未记录", 12, Muted));
            return line.Tip($"卷空闲  {Bytes(info.Observations?.StartFree)} → {Bytes(info.Volume.Space.Free)}").At(top: 4);
        }
        clues.Children.Add(T("扫描期间的卷占用变化", 13, Ink, true));
        clues.Children.Add(Sample("起点", a));
        clues.Children.Add(Sample("终点", b));
        clues.Children.Add(Note("扫描中仍可能发生读写。区间内的变动可能已计入文件，不能再相加。", Muted, 12.5).At(top: 5));
        var columns = _narrow ? (FrameworkElement)V(bridge, Divider().At(top: 16, bottom: 16), clues)
            : GridOf((-1, bridge), (43, Divider(true).Align(HorizontalAlignment.Center, VerticalAlignment.Stretch)), (-1, clues));
        return Box(V(header, formula, exact, Divider().At(top: 15, bottom: 15), columns), CardColor, _compact ? 16 : 21)
            .As("差额来源", "ResidualPanel");
    }
}
