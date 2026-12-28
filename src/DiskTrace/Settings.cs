using System.Windows.Controls.Primitives;

namespace DiskTrace;

public partial class MainWindow
{
    readonly HashSet<Guid> _checked = [];
    string? _manageKey;

    FrameworkElement SettingsPage()
    {
        var title = Ends(H(Symbol("settings").At(right: 11), T("设置与历史管理", 20, Ink, true),
            Badge(VersionLabel).At(left: 11).As("当前版本 " + VersionLabel, "AppVersion")),
            Btn("返回", () => Navigate(_report == null ? Screen.Usage : Screen.Changes), "back", "outline", true));
        var groups = _state.Records.GroupBy(x => x.Info.Volume.Key)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Info.End).ToList());
        string selectedKey = _manageKey ?? _volume.Key;
        if (!groups.TryGetValue(selectedKey, out var list))
        {
            list = groups.Values.FirstOrDefault() ?? [];
            if (list.Count > 0) selectedKey = list[0].Info.Volume.Key;
        }
        _checked.RemoveWhere(id => !list.Any(x => x.Info.Id == id));
        var header = V(T("本机历史空间", 17, Ink, true), Flow(Amount(_state.Bytes, 22, Accent),
            T("    /    1 GiB 预算", 13, Muted).At(top: 4)), Meter((double)_state.Bytes / _state.Budget, Blue, 8).At(top: 7, bottom: 7),
            Note($"{_state.Records.Count:N0} 份记录  ·  每卷保留最近 7 份。第 8 份成功后淘汰最早一份。"),
            Ends(PathText(_store.Location), CopyTool(_store.Location)).At(top: 3),
            _state.Damaged + _state.LeftOver > 0 ? Note($"另有 {_state.Damaged} 份记录无法读取、{_state.LeftOver} 份暂存未清理。", Amber) : null);
        var schedule = DailyPanel(list);
        FrameworkElement panels = _narrow ? V(Box(header), Box(schedule).At(top: 12))
            : GridOf((-1, Box(header)), (15, null), (-1, Box(schedule)));
        var manage = V();
        var all = Btn("清空本机历史", () => ConfirmDelete(_state.Records, true), "trash", "danger", true);
        all.IsEnabled = (_state.Records.Count > 0 || _state.Damaged + _state.LeftOver > 0) && !_editing && _scan == null;
        if (list.Count > 0)
        {
            var volume = list[0].Info.Volume;
            string KeyText(Volume v) => ShortTitle(v.Title) + "  ·  " + v.Serial.ToString("X8");
            var choose = Picker(KeyText(volume), "drive", menu =>
            {
                foreach (var group in groups)
                {
                    var v = group.Value[0].Info.Volume;
                    menu.Add(KeyText(v) + "  ·  " + group.Value.Count + " 份", () =>
                    { _manageKey = v.Key; _checked.Clear(); Render(); }, selectedKey == v.Key);
                }
            }, true);
            var remove = Btn("移除所选", () => ConfirmDelete(list.Where(x => _checked.Contains(x.Info.Id)).ToList(), false), "trash", "outline", true);
            remove.IsEnabled = _checked.Count > 0 && _scan == null && !_editing;
            var clearVolume = Btn("清除此卷", () => ConfirmDelete(list, false), style: "muted", small: true);
            clearVolume.IsEnabled = _scan == null && !_editing;
            manage.Children.Add(Ends(choose, H(remove, clearVolume.At(5), all.At(5))).At(bottom: 7));
            foreach (var row in list)
            {
                var h = row.Info;
                var check = new CheckBox
                {
                    IsChecked = _checked.Contains(h.Id), VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Content = T(h.Stamp, 13.5, Ink, true).At(left: 8), Padding = new Thickness(4)
                }.As("选择 " + h.Stamp);
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) _checked.Add(h.Id); else _checked.Remove(h.Id);
                    remove.IsEnabled = _checked.Count > 0 && _scan == null && !_editing;
                };
                var view = Btn("查看", () => Run(() => ViewStored(h)), "map", "link", true);
                manage.Children.Add(Divider());
                manage.Children.Add(GridOf((-1.65, check), (-1, T($"{h.Trigger} · {h.FileCount:N0} 个文件", 12.5, Muted)),
                    (-1, T("空闲 " + Size(h.Volume.Space.Free), 13, Muted)), (-1, T("历史占用 " + Size(row.Bytes), 13, Ink, true)),
                    (0, view)).At(0, 6, 0, 6));
            }
        }
        else manage.Children.Add(Ends(Note("本机还没有可用记录。"), all));
        var foot = V(Lead(Icon("shield", 17, Teal).At(right: 7), Note("扫描只读取文件系统元数据，历史保存路径、文件标识、大小和时间。原文件移除后，记录仍可能保留路径。")),
            Note("增长标记仅对选中的两份记录生效。移除任一记录时，相关标记一起移除。清空本机历史还会关闭每日记录。").At(top: 7),
            Note($"盘迹 DiskTrace  {VersionLabel}  ·  Windows x64  ·  本机固定 NTFS 卷  ·  1 GiB = 1,073,741,824 B  ·  1 GB = 1,000,000,000 B", Faint, 12).At(top: 12));
        return V(title.At(bottom: 17),
            AppearancePanel().At(bottom: 14),
            Demo ? Hint("正在体验示例。下面管理的是真实本机历史，示例和示例标记不会写入磁盘。", true).At(bottom: 12) : null,
            _scan != null ? Hint("正在扫描。完成或取消后即可移除历史。").At(bottom: 12) : null,
            panels, Box(manage).At(top: 14), foot.At(2, 17));
    }

    FrameworkElement DailyPanel(List<HistoryEntry> list)
    {
        if (list.Count == 0) return V(T("每日记录", 17, Ink, true), Note("默认关闭。保存第一份记录后，可以为该卷开启每日扫描。").At(top: 12),
            Note("仅在盘迹运行时生效。关闭后无常驻服务，也不会开机自启。").At(top: 9));
        var h = list[0].Info;
        var key = h.Volume.Key;
        var plan = _prefs.Plan(key);
        var next = plan.Next(h);
        bool online = _volumes.Any(v => v.Key == key && v.Supported);
        var state = plan.Enabled ? plan.Paused ? "已暂停" : "已开启" : "已关闭";
        string status = !online ? "磁盘已离线，等待下次重新连接。" : next.HasValue ?
            next.Value <= DateTimeOffset.UtcNow ? "已到期，空闲时补扫一次。" : $"下次检查  {next.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}" :
            "距最近一次成功扫描满 24 小时后记录。";
        var toggle = Btn(plan.Enabled ? "关闭每日记录" : "开启每日记录", () =>
            Run(() => ChangePlan(key, plan with { Enabled = !plan.Enabled, Paused = false })), "clock", plan.Enabled ? "outline" : "primary", true);
        toggle.IsEnabled = !_editing && (online || plan.Enabled);
        var pause = plan.Enabled ? Btn(plan.Paused ? "继续" : "暂停",
            () => Run(() => ChangePlan(key, plan with { Paused = !plan.Paused })), plan.Paused ? "play" : "pause", "soft", true).At(right: 8) : null;
        return V(Ends(T(h.Volume.Drive + "  每日记录", 17, Ink, true), Badge(state, plan.Enabled && !plan.Paused ? Teal : Muted, plan.Enabled && !plan.Paused ? Mint : Soft)),
            Note("仅在盘迹运行时扫描。退出后停止，错过的记录在下次打开时补一次。失败或取消后等待 24 小时。").At(top: 10),
            Note(status, Accent).At(top: 8), H(pause, toggle).At(top: 11));
    }

    async Task ViewStored(ScanInfo info)
    {
        var v = _volumes.FirstOrDefault(v => v.Key == info.Volume.Key) ?? info.Volume with { Unsupported = "磁盘未连接，只能查看已保存的记录。" };
        if (v.Key != _volume.Key)
        {
            _volume = v;
            RefreshHistory();
            ResetHistoryControls();
            ResetReport();
            ClearBrowser();
            _a = _b = null; _report = null; _known = [];
        }
        await LoadRange(_history.FirstOrDefault(h => h.BlockReason(info) == null), info, Screen.Usage);
    }

    void ConfirmDelete(List<HistoryEntry> records, bool all)
    {
        if (_editing || _scan != null || records.Count == 0 && !all) return;
        var dialog = Dialog("移除盘迹历史", 572);
        bool last = records.GroupBy(x => x.Info.Volume.Key).Any(g => _state.For(g.Key).Count == g.Count());
        var list = V();
        foreach (var r in records)
            list.Children.Add(Note($"{r.Info.Volume.Title}  ·  {r.Info.Stamp}  ·  {Size(r.Bytes)}").At(bottom: 5));
        bool confirmed = false;
        var cancel = Btn("取消", dialog.Close);
        cancel.IsCancel = true;
        var body = V(T(all ? "清空本机全部历史？" : $"移除选中的 {records.Count} 份记录？", 19, Ink, true),
            Note("只会移除盘迹保存的扫描记录，原文件不会受影响。", Ink, 14).At(top: 12),
            last ? Hint("包含该卷最后一份记录。移除后，需要重新建立比较起点。", true).At(top: 10) : null,
            Box(list, Soft, 12, 9, Clear).At(top: 13),
            Note(all ? $"将移除 {records.Count} 份有效记录、不可读记录、暂存、标记和扫描设置。外观设置保留。" : "同时移除涉及这些记录的已知标记。").At(top: 10),
            H(cancel, Btn("确认移除", () => { confirmed = true; dialog.Close(); }, "trash", "danger").At(10))
                .Align(HorizontalAlignment.Right).At(top: 18));
        DialogContent(dialog, body);
        dialog.ShowDialog();
        if (confirmed && _scan == null) Run(() => DeleteHistory(records.Select(r => r.Info.Id).ToList(), all));
    }

    async Task DeleteHistory(List<Guid> ids, bool all)
    {
        if (_editing || _scan != null) return;
        _editing = true;
        _loading?.Cancel();
        _query?.Cancel();
        try
        {
            var result = await Task.Run(() => _store.Delete(ids, all));
            _checked.Clear();
            if (all)
            {
                if (_prefs.DarkMode) await SavePreferences(copy =>
                {
                    copy.SelectedVolume = null;
                    copy.Daily.Clear();
                });
                else _prefs = new Preferences();
            }
            _state = await Task.Run(_store.List);
            if (!all) await SavePreferences(copy =>
            {
                foreach (var key in copy.Daily.Keys.Where(k => _state.For(k).Count == 0).ToList()) copy.Daily.Remove(key);
            });
            bool invalid = !Demo && (all || ids.Contains(_a?.Info.Id ?? Guid.Empty) || ids.Contains(_b?.Info.Id ?? Guid.Empty));
            RefreshHistory();
            if (invalid)
            {
                _a = _b = null; _known = []; _report = null;
                ResetHistoryControls(); ResetReport(); ClearBrowser();
                await DefaultView();
            }
            string summary = $"已移除 {result.Removed} 份记录，本机历史现占 {Size(_state.Bytes)}。";
            if (result.Failed != 0) summary += $" 有 {result.Failed} 项未能清除，仍保留 {_state.Records.Count} 份记录。";
            Message(summary, result.Failed > 0);
        }
        finally { _editing = false; Render(); }
    }
}
