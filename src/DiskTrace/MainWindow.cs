using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using K = System.Windows.Input.Key;

namespace DiskTrace;

public partial class MainWindow : Window
{
    enum Screen { Changes, Usage, History, Settings }

    internal readonly DockPanel Surface = new() { Background = C(BackgroundColor), LastChildFill = true };
    readonly Border _top = new() { Background = C(CardColor), BorderBrush = C(Line), BorderThickness = new Thickness(0, 0, 0, 1) };
    readonly Border _activity = new();
    readonly Border _feedback = new();
    readonly Border _busy = new();
    readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalContentAlignment = VerticalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch };
    readonly Border _content = new() { MaxWidth = 1460 };
    readonly DispatcherTimer _dailyTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    readonly Func<VolumeScanner, Volume, string, Snapshot> _capture;

    HistoryStore _store = null!;
    HistoryState _state = new([], 0, 0, 0, HistoryStore.DefaultBudget);
    Preferences _prefs = new();
    List<Volume> _volumes = [];
    readonly List<Snapshot> _demoHistory = DemoData.Samples();
    readonly Lazy<List<Snapshot>> _folderDemo = new(FolderDemo.Create);
    List<Snapshot> _demo => Demo && _volume.Serial == 1 ? _folderDemo.Value : _demoHistory;
    readonly Dictionary<(Guid, Guid), HashSet<FileKey>> _demoMarks = [];
    Volume _volume = DemoData.Volume;
    List<ScanInfo> _history = [];
    Snapshot? _a, _b;
    Report? _report;
    HashSet<FileKey> _known = [];
    Screen _screen = Screen.Usage;
    CancellationTokenSource? _scan, _loading;
    bool _ready, _closing, _exitAfterScan, _editing, _scanningDaily;
    string? _scanKey;
    bool _compact, _narrow;
    double _viewport;
    bool Demo => _volume.GuidPath == DemoData.DemoKey;
    bool CanScan => !Demo && _volume.Supported && _scan == null && !_editing;
    bool IsOld => _b != null && _history.FirstOrDefault()?.Id != _b.Info.Id;
    internal bool Working => _loading != null || _scan != null || _editing || _querying;
    internal bool Ready => _ready;

    public MainWindow() : this(null) { }
    internal MainWindow(HistoryStore? store, Func<VolumeScanner, Volume, string, Snapshot>? capture = null,
        Action<string>? writeClipboard = null)
    {
        ApplyTheme(IsDark);
        _writeClipboard = writeClipboard ?? Clipboard.SetText;
        _capture = capture ?? ((reader, volume, trigger) => reader.Scan(volume, trigger));
        if (store != null) _store = store;
        Title = "盘迹 DiskTrace  " + VersionLabel;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        SourceInitialized += (_, _) => ThemeTitleBar(this);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1220, area.Width);
        Height = Math.Min(820, area.Height);
        MinWidth = Math.Min(720, area.Width);
        MinHeight = Math.Min(400, area.Height);
        if (area.Height < 840 || area.Width < 1250) WindowState = WindowState.Maximized;
        foreach (var row in new[] { _top, _activity, _feedback, _busy })
        {
            DockPanel.SetDock(row, Dock.Top);
            Surface.Children.Add(row);
        }
        _scroller.Content = _content;
        Surface.Children.Add(_scroller);
        Content = new Grid { Children = { Surface, _copyNotice } };
        _copyTimer.Tick += (_, _) => { _copyTimer.Stop(); _copyNotice.Visibility = Visibility.Collapsed; };
        _content.Child = H(Logo(34).At(right: 12), T("正在读取本机记录…", 16, Muted)).At(36, 36);
        _messageTimer.Tick += (_, _) => ClearMessage();
        _dailyTimer.Tick += (_, _) => TryDaily();
        PreviewKeyDown += OnKey;
        Closing += ConfirmClose;
        Closed += (_, _) =>
        {
            _closing = true;
            _loading?.Cancel();
            _query?.Cancel();
            StopPlayback();
            _copyTimer.Stop();
            _messageTimer.Stop(); _progressTimer.Stop(); _dailyTimer.Stop();
        };
        Surface.SizeChanged += (_, e) =>
        {
            SetViewport(e.NewSize.Width, e.NewSize.Height);
            FitSpacePanels();
        };
        Loaded += async (_, _) => await InitializeAsync();
    }

    internal void SetViewport(double width, double height)
    {
        int oldHistoryLayout = HistoryLayout;
        _availableHeight = height;
        bool narrow = width < 965, compact = width < 1090;
        bool changed = narrow != _narrow || compact != _compact || (width < 790) != (_viewport < 790)
            || (width < 1175) != (_viewport < 1175)
            || (_screen == Screen.History && oldHistoryLayout != HistoryLayout);
        _narrow = narrow; _compact = compact; _viewport = width;
        if (_ready && changed) Render();
    }

    internal async Task InitializeAsync()
    {
        if (_ready) return;
        try
        {
            var data = await Task.Run(() =>
            {
                var store = _store ?? new HistoryStore();
                Preferences settings;
                bool reset = false;
                try { settings = store.Settings(); }
                catch (Exception e) when (e is ScanException or IOException or UnauthorizedAccessException)
                {
                    settings = new();
                    reset = true;
                }
                return (store, state: store.List(), settings, volumes: Volumes.GetAll(), reset);
            });
            (_store, _state, _prefs, _volumes, _) = data;
            ApplyTheme(_prefs.DarkMode);
            ThemeTitleBar(this);
            _ready = true;
            var initial = _volumes.FirstOrDefault(v => v.Key == _prefs.SelectedVolume) ?? _volumes.FirstOrDefault();
            if (initial == null) throw new ScanException("没有可供选择的本地磁盘。");
            // Do not rewrite the preferences merely by opening the app.
            _prefs.SelectedVolume = initial.Key;
            await SwitchVolume(initial);
            if (_state.Damaged != 0 || _state.LeftOver != 0)
                Message($"有 {_state.Damaged} 份记录无法读取，{_state.LeftOver} 份暂存仍待处理。可在设置中管理历史。", true);
            if (data.reset)
                Message("本地设置无法读取，已停用每日记录。扫描历史仍可查看。下次保存设置时会重建配置。", true);
            _dailyTimer.Start();
            TryDaily();
        }
        catch (Exception e)
        {
            _ready = false;
            _content.Child = Box(V(T("未能打开本地历史", 19, Ink, true),
                Note(ErrorText(e)).At(top: 10), Note("请确认本地应用数据目录可写，然后重试。").At(top: 6),
                Btn("重试", () => Run(InitializeAsync), "refresh", "primary").Align().At(top: 14))).At(30, 28, 30);
        }
    }

    void Run(Func<Task> task) => _ = Guard(task);
    async Task Guard(Func<Task> task)
    {
        try { await task(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Message(ErrorText(e), true); }
    }

    static string ErrorText(Exception e) => e switch
    {
        ScanException => e.Message,
        IOException when (e.HResult & 0xffff) == 112 => "本地磁盘空间不足，请管理历史后重试。",
        UnauthorizedAccessException or SecurityException => "没有读写本地历史的权限，请检查保存位置。",
        OperationCanceledException => "已取消。",
        IOException => "本地文件暂时无法读写，请检查磁盘空间和文件访问状态。",
        _ => $"这次操作未完成，请重试。错误类型为 {e.GetType().Name}。"
    };

    void Message(string text, bool warning = false, FrameworkElement? action = null)
    {
        _messageTimer.Stop();
        var close = Tool("close", "关闭提示", ClearMessage);
        _feedback.Child = Hint(text, warning, H(action, close)).At(22, 10, 22);
        if (!warning) _messageTimer.Start();
    }
    void ClearMessage() { _messageTimer.Stop(); _feedback.Child = null; }

    async Task SwitchVolume(Volume v, Screen? prefer = null)
    {
        StopPlayback();
        _loading?.Cancel();
        _query?.Cancel();
        _volume = v;
        _a = _b = null;
        _report = null;
        _known = [];
        _manageKey = null;
        _checked.Clear();
        ClearMessage();
        ClearBrowser();
        ResetReport();
        ResetHistoryControls();
        RefreshHistory();
        _screen = prefer ?? Screen.Usage;
        PageChrome(false);
        _content.Child = Note("正在读取所选磁盘的记录…").At(28, 25);
        bool saveFailed = false;
        if (!Demo && v.Supported && _prefs.SelectedVolume != v.Key)
        {
            try { await SavePreferences(copy => copy.SelectedVolume = v.Key); }
            catch (Exception e) when (e is ScanException or IOException or UnauthorizedAccessException) { saveFailed = true; }
            if (_volume != v) return;
        }
        await DefaultView(prefer);
        if (saveFailed && _volume == v) Message("已切换磁盘，本次选择未能保存。请检查本机历史的保存位置。", true);
    }

    void RefreshHistory()
    {
        _history = Demo ? _demo.Select(s => s.Info).OrderByDescending(s => s.End).ToList() : _state.For(_volume.Key);
    }

    // Serialise updates from the scan scheduler, drive picker and appearance
    // page. Build each copy from the last successful write inside the gate.
    readonly SemaphoreSlim _preferencesWriter = new(1, 1);

    async Task SavePreferences(Action<Preferences> edit)
    {
        await _preferencesWriter.WaitAsync();
        try
        {
            var copy = _prefs with { Daily = new(_prefs.Daily) };
            edit(copy);
            await Task.Run(() => _store.Save(copy));
            _prefs = copy;
        }
        finally { _preferencesWriter.Release(); }
    }

    async Task DefaultView(Screen? prefer = null, Snapshot? saved = null)
    {
        var latest = _history.FirstOrDefault();
        if (latest == null)
        {
            _a = _b = null; _report = null; _known = [];
            _screen = prefer ?? Screen.Usage;
            Render(true);
            return;
        }
        var previous = _history.FirstOrDefault(h => h.BlockReason(latest) == null);
        await LoadRange(previous, latest, prefer ?? (previous == null ? Screen.Usage : Screen.Changes), saved);
    }

    async Task LoadRange(ScanInfo? first, ScanInfo end, Screen target, Snapshot? saved = null,
        bool replay = false, bool scheduled = false)
    {
        if (first?.BlockReason(end) is { } reason) { Message(reason, true); return; }
        if (replay) _frameRequest?.Cancel(); else StopPlayback();
        if (!scheduled) _loading?.Cancel();
        using var request = new CancellationTokenSource();
        if (!scheduled) _loading = request;
        if (replay) _frameRequest = request;
        var token = request.Token;
        var dwell = scheduled ? Task.Delay(ReplayInterval, token) : Task.CompletedTask;
        var oldA = _a; var oldB = _b;
        var demo = Demo;
        var samples = demo ? _demo : null;
        bool committed = false;
        var marks = demo && first != null ? _demoMarks.GetValueOrDefault((first.Id, end.Id)) : null;
        if (!replay)
            _busy.Child = new ProgressBar { IsIndeterminate = true, Height = 3, BorderThickness = new Thickness(0), Foreground = C(Blue) };
        try
        {
            Snapshot Read(ScanInfo info)
            {
                token.ThrowIfCancellationRequested();
                if (saved?.Info.Id == info.Id) return saved;
                if (oldA?.Info.Id == info.Id) return oldA;
                if (oldB?.Info.Id == info.Id) return oldB;
                if (samples != null) return samples.First(s => s.Info.Id == info.Id);
                return _store.Load(info, token);
            }
            var data = await Task.Run(async () =>
            {
                Snapshot? ReadStart()
                {
                    try { return first == null ? null : Read(first); }
                    catch (ScanException) { return null; }
                }
                var startRead = Task.Run(ReadStart, token);
                var endRead = Task.Run(() => Read(end), token);
                await Task.WhenAll((Task)startRead, endRead);
                var b = await endRead;
                var a = await startRead;
                var report = a == null ? null : Comparison.Compare(a, b, token);
                bool marksUnavailable = false;
                HashSet<FileKey> known = [];
                if (report != null)
                {
                    try { known = demo ? marks ?? [] : _store.Known(report); }
                    catch (Exception e) when (e is ScanException or IOException or UnauthorizedAccessException)
                    { marksUnavailable = true; }
                }
                var rootItems = new BrowserQuery().Run(b, token);
                // Playback only needs a ranked root. The full folder catalog
                // is created on demand when the user opens the occupancy view.
                var view = replay && (first == null || a != null) ? null : SpaceView.Build(b, 0, rootItems, token);
                return (a, b, report, known, rootItems, marksUnavailable, view);
            }, token);
            await dwell;
            if (token.IsCancellationRequested || _closing ||
                (replay ? _frameRequest != request || _screen != Screen.History : _loading != request)) return;
            var preserved = replay ? _selectedGroup : null;
            (_a, _b, _report, _known) = (data.a, data.b, data.report, data.known);
            bool missingStart = first != null && data.a == null;
            if (missingStart) StopPlayback();
            _screen = missingStart ? Screen.Usage : target;
            ResetReport();
            _selectedGroup = preserved;
            ClearBrowser();
            _browserId = data.view == null ? null : end.Id;
            _ranked = _items = _rootItems = data.rootItems;
            _space = data.view;
            _selected = _items.Count == 0 ? null : _items[0];
            SetHistoryRange(data.a?.Info, end, replay && !missingStart);
            if (replay && !missingStart)
            {
                _seeking = null;
                RefreshFrame(oldB?.Info.Metric == end.Metric && oldB.Info.Scope == end.Scope);
                committed = true;
            }
            else Render(!replay);
            if (missingStart)
                Message("起点记录无法读取，已单独显示终点占用。可在扫描历史中改选起点。", true);
            else if (data.marksUnavailable)
                Message("这段时间的已知标记无法读取，暂将全部增长列为待调查。再次标记会重建本组标记。", true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            StopPlayback();
            _screen = Screen.History;
            Render();
            Message(ErrorText(e), true);
        }
        finally
        {
            if (_loading == request) { _loading = null; _busy.Child = null; }
            if (_frameRequest == request)
            {
                _frameRequest = null;
                if (committed) QueueNextFrame(oldA);
            }
        }
    }

    void Navigate(Screen target)
    {
        StopPlayback();
        if (target != Screen.Usage) _focusMap = false;
        _loading?.Cancel();
        ClearMessage();
        _screen = target;
        if (target == Screen.Usage && _b != null && _browserId != _b.Info.Id)
        {
            Run(async () => { await UpdateBrowser(new()); _scroller.ScrollToHome(); });
            return;
        }
        Render(true);
    }

    bool MapFillsWindow => _screen == Screen.Usage && _b != null && _space != null && _focusMap && !_catalogOpen;

    void PageChrome(bool map)
    {
        _top.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        _top.Child = map ? null : Header();
        // Give the map a finite viewport so it can fill the available client area
        // even when entering from a scrolled page, or after a DPI/size change.
        _scroller.VerticalScrollBarVisibility = map ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    }

    internal void Render(bool top = false)
    {
        if (!_ready || _closing) return;
        _replay = null;
        bool map = MapFillsWindow;
        PageChrome(map);
        bool exploring = _screen == Screen.Usage && _b != null;
        _content.MaxWidth = exploring ? double.PositiveInfinity : 1460;
        _content.Padding = map ? new Thickness(0) : exploring ? new Thickness(_compact ? 13 : 20, 12, _compact ? 13 : 20, 18) :
            _compact ? new Thickness(19, 18, 19, 26) : new Thickness(32, 23, 32, 28);
        _content.Child = _screen switch
        {
            Screen.History => HistoryPage(),
            Screen.Settings => SettingsPage(),
            Screen.Changes when _report != null => ReportPage(),
            Screen.Changes => NoComparison(),
            Screen.Usage when _b != null => UsagePage(),
            _ => Welcome()
        };
        if (top || map) _scroller.ScrollToHome();
    }

    internal bool MapShortcut(K key, ModifierKeys modifiers)
    {
        if (!_ready || _screen != Screen.Usage || _space == null) return false;
        if (key == K.F11) { ToggleMapFocus(); return true; }
        if (!MapFillsWindow) return false;
        if (key == K.F && modifiers == ModifierKeys.Control)
        { ShowMapSearch(); return true; }
        if (key == K.Escape)
        {
            if (_searchBox != null) HideMapSearch();
            else ToggleMapFocus();
            return true;
        }
        return false;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (!_ready) return;
        if (MapShortcut(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (e.Key == K.F && Keyboard.Modifiers == ModifierKeys.Control && _screen == Screen.Usage && _searchBox != null)
        { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox && e.Key is not K.Escape && e.SystemKey != K.Up) return;
        if (e.Key == K.F5 && CanScan) { Run(() => StartScan(_volume)); e.Handled = true; }
        else if (e.Key == K.Escape || Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == K.Up)
        {
            if (_feedback.Child != null) ClearMessage();
            else if (_playing) StopPlayback();
            else if (e.Key == K.Escape && _screen == Screen.Usage && _catalogOpen) SetCatalog(false);
            else if (_screen == Screen.Usage && _b != null) BrowserBack();
            else if (_screen == Screen.Settings) Navigate(_report != null ? Screen.Changes : Screen.Usage);
            else if (_screen == Screen.Changes && _gapOpen) { _gapOpen = false; Render(); }
            e.Handled = true;
        }
        else if (_screen == Screen.History && e.Key is K.Left or K.Right)
        {
            StepPlayback(e.Key == K.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    void ConfirmClose(object? sender, CancelEventArgs e)
    {
        if (_savingTheme) { _closeAfterTheme = true; e.Cancel = true; return; }
        if (_scan == null) return;
        e.Cancel = true;
        if (MessageBox.Show(this, "仍在扫描。要取消本次扫描并退出吗？\n选择“否”将继续等待。", "盘迹 DiskTrace",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        { _exitAfterScan = true; CancelScan(); }
    }
}
