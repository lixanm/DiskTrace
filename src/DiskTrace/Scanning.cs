using System.Diagnostics;

namespace DiskTrace;

public partial class MainWindow
{
    TextBlock? _scanStatus;
    TextBlock? _scanLocation;
    Button? _stopButton;
    ScanProgress _progress;
    readonly Stopwatch _elapsed = new();
    string _scanDrive = "";

    void CancelScan()
    {
        if (_scan == null) return;
        _scan.Cancel();
        if (_stopButton != null) _stopButton.IsEnabled = false;
        UpdateProgress();
    }

    void UpdateProgress()
    {
        if (_scan == null || _scanStatus == null || _scanLocation == null) return;
        var step = _scan.IsCancellationRequested ? "正在取消…" : _progress.Step;
        _scanStatus.Text = $"{_scanDrive}  ·  {step}     已处理 {_progress.Processed:N0} 项     跳过 {_progress.Skipped:N0} 项     {Duration(_elapsed.Elapsed)}";
        _scanLocation.Text = _progress.Location;
    }

    void BeginProgress(Volume v)
    {
        _scanDrive = v.Drive + (_scanningDaily ? " 每日记录" : " 手动扫描");
        _progress = new(0, 0, v.Root, "准备扫描");
        _scanStatus = T("", 13, Accent, true);
        _scanLocation = T("", 12, Muted);
        _stopButton = Btn("取消扫描", CancelScan, "close", "outline", true).As("取消扫描", "CancelScan");
        var bar = new ProgressBar { Height = 3, IsIndeterminate = true, BorderThickness = new Thickness(0), Background = C(Pale), Foreground = C(Blue) };
        _activity.Child = Box(V(Ends(V(_scanStatus, _scanLocation.At(top: 3)), _stopButton.At(12)).At(24, 10, 24, 9), bar), Pale, 0, 0, Clear);
        _elapsed.Restart();
        UpdateProgress();
        _progressTimer.Tick += OnProgress;
        _progressTimer.Start();
    }
    void OnProgress(object? sender, EventArgs e) => UpdateProgress();

    async Task StartScan(Volume selected, bool daily = false)
    {
        if (_scan != null || _editing || !selected.Supported || selected.GuidPath == DemoData.DemoKey || _closing) return;
        using var run = new CancellationTokenSource();
        _scan = run;
        _scanKey = selected.Key;
        _scanningDaily = daily;
        StopPlayback();
        ClearMessage();
        BeginProgress(selected);
        Render();
        var last = _state.For(selected.Key).FirstOrDefault();
        var token = run.Token;
        var progress = new Progress<ScanProgress>(x =>
        {
            if (_scan != run) return;
            _progress = x;
            UpdateProgress();
        });
        Snapshot? saved = null;
        Publication? published = null;
        string? failure = null;
        try
        {
            if (daily) await SavePlan(selected.Key, _prefs.Plan(selected.Key).Delay(DateTimeOffset.UtcNow));
            var result = await Task.Run(() =>
            {
                _store.Preflight(selected);
                var scanner = new VolumeScanner(_store.Location, ((IProgress<ScanProgress>)progress).Report, token);
                var snapshot = _capture(scanner, selected, daily ? "每日" : "手动");
                ((IProgress<ScanProgress>)progress).Report(new(snapshot.Count + snapshot.Folders.Count - 1, snapshot.Gaps.Count,
                    "正在校验并保存本地历史，之前的记录仍可浏览", "正在保存记录"));
                return (snapshot, publication: _store.Publish(snapshot, token));
            }, token);
            saved = result.snapshot;
            published = result.publication;
            _state = published.State;
            int i = _volumes.FindIndex(v => v.Key == selected.Key);
            if (i >= 0) _volumes[i] = saved.Info.Volume;
        }
        catch (OperationCanceledException)
        {
            failure = "已取消扫描，本次未保存。" + (last == null ? "" : $" 已保留 {last.Stamp} 的记录。");
        }
        catch (Exception e) { failure = ErrorText(e); }
        finally
        {
            _progressTimer.Stop(); _progressTimer.Tick -= OnProgress;
            _activity.Child = null;
            _elapsed.Stop();
            if (_prefs.Plan(selected.Key).Enabled)
            {
                var plan = _prefs.Plan(selected.Key);
                try
                {
                    await SavePlan(selected.Key, saved != null ? plan with { RetryAfter = null } : plan.Delay(DateTimeOffset.UtcNow));
                }
                catch
                {
                    _prefs.Daily[selected.Key] = plan.Delay(DateTimeOffset.UtcNow);
                    failure = (failure ?? "") + " 每日记录设置暂时无法保存。";
                }
            }
            _scan = null;
            _scanKey = null;
            _scanningDaily = false;
        }
        if (_exitAfterScan) { Close(); return; }
        if (_closing) return;
        if (saved != null)
        {
            if (_volume.Key == selected.Key)
            {
                _volume = saved.Info.Volume;
                RefreshHistory();
                ResetHistoryControls();
                await DefaultView(saved: saved);
            }
            else
            {
                Render();
                Message($"{selected.Drive} 扫描完成，已保存本次记录。", false, Btn("查看", () => Run(() => SwitchVolume(saved.Info.Volume)), style: "link", small: true));
            }
            if (published?.CleanupFailures > 0) failure = "本次已保存，部分过期记录未能清除，请管理历史。";
            else if (published?.Rotated > 0) Message($"已保存 {selected.Drive}，按保留策略轮换了最早的 {published.Rotated} 份记录。");
        }
        else Render();
        if (failure != null)
            Message(failure, true, Btn("管理历史", () => Navigate(Screen.Settings), style: "link", small: true));
    }

    Task SavePlan(string key, DailyPlan plan) => SavePreferences(copy => copy.Daily[key] = plan);

    void TryDaily()
    {
        if (!_ready || _closing || _scan != null || _editing || _loading != null || OwnedWindows.Count > 0) return;
        var current = DateTimeOffset.UtcNow;
        foreach (var volume in _volumes.Where(v => v.Supported))
        {
            var plan = _prefs.Plan(volume.Key);
            if (!plan.Due(_state.For(volume.Key).FirstOrDefault(), current, false)) continue;
            Run(() => StartScan(volume, true));
            break;
        }
    }

    async Task ChangePlan(string key, DailyPlan next)
    {
        if (_editing) return;
        _editing = true;
        try
        {
            await SavePlan(key, next);
            if ((!next.Enabled || next.Paused) && _scanningDaily && _scanKey == key) CancelScan();
            if (_scan == null) _state = await Task.Run(_store.List);
        }
        finally { _editing = false; Render(); }
        if (next.Enabled && !next.Paused) TryDaily();
    }

    async Task RefreshVolumes()
    {
        var volumes = await Task.Run(Volumes.GetAll);
        _volumes = volumes;
        if (!Demo)
        {
            var same = volumes.FirstOrDefault(v => v.Key == _volume.Key && v.Root == _volume.Root);
            if (same == null)
            {
                _volume = _volume with { Unsupported = "磁盘已离线或被替换。可以查看本地历史。" };
                Message("磁盘已离线或身份变化，请重新选择。", true);
            }
            else _volume = same;
        }
        Render();
    }
}
