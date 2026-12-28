using DiskTrace;
using DiskTrace.Core;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    static async Task AppearanceWorkflow(string home)
    {
        string location = Path.Combine(home, "appearance");
        var store = new HistoryStore(location);
        string file = Path.Combine(location, "preferences.json");
        const string legacy = """{"Daily":{"legacy":{"Enabled":false}}}""";
        File.WriteAllText(file, legacy);
        var version = "v" + typeof(App).Assembly.GetName().Version!.ToString(3);

        async Task Start(bool dark)
        {
            Expect(HistoryStore.StartupDarkMode(location) == dark, "theme available before the first window");
            shell = new MainWindow(new HistoryStore(location), writeClipboard: CaptureClipboard);
            Layout(1200, 770);
            await shell.InitializeAsync();
            await Idle();
            Expect(shell.Title.Contains(version) && shell.Ready, "version comes from the executable");
            CheckPalette(dark);
        }

        void CheckPalette(bool dark)
        {
            Expect(Ui.IsDark == dark, "applied expected theme");
            var surface = ((SolidColorBrush)shell.Surface.Background).Color;
            var text = Ui.C(Ui.Ink).Color;
            Expect(dark ? surface.R < 40 && text.R > 220 : surface.R > 210 && text.R < 50, "readable surface");
            Expect(Ui.C(Ui.White).Color == Colors.White, "labels on saturated cells remain white");
            Expect(Ui.C(Ui.CardColor).Color == ((SolidColorBrush)Application.Current.FindResource("CardBrush")).Color,
                "XAML and programmatic backgrounds agree");
        }

        await Start(false);
        Expect(File.ReadAllText(file) == legacy, "old preferences stay unmodified on startup");
        await Click("Preview:Usage");
        await Click("TabSettings");
        Expect(Text(version) && Id<Border>("AppVersion").ActualWidth > 30, "version is on the settings page");
        AppearanceShot("appearance-light");
        var oldPanel = Id<Border>("Appearance");
        await Click("ThemeDark");
        CheckPalette(true);
        Expect(((SolidColorBrush)oldPanel.Background).Color == Ui.C(Ui.CardColor).Color, "existing visuals are rethemed");
        Expect(store.Settings().DarkMode && store.Settings().Daily.ContainsKey("legacy"), "save dark without losing schedule");
        Expect(AutomationProperties.GetName(Id<Button>("ThemeDark")).Contains("已选中"), "accessible dark selection");
        AppearanceShot("appearance-dark");
        foreach (var (w, h) in new[] { (720, 400), (853, 444), (1280, 655) })
        {
            Layout(w, h);
            var option = Id<Button>("ThemeDark");
            var bounds = option.TransformToAncestor(shell.Surface).TransformBounds(new Rect(option.RenderSize));
            Expect(bounds.Left > 0 && bounds.Right < w && bounds.Top > 0 && bounds.Bottom < h,
                "theme buttons fit at " + w);
        }
        Layout(1200, 770);
        await Click("TabUsage");
        Shot("overview-dark", 1440, 940);
        Layout(1200, 770);
        var search = Id<TextBox>("Search");
        Expect(search.Foreground is SolidColorBrush { Color.R: > 220 } &&
            search.Background is SolidColorBrush { Color.R: < 70 }, "dark inputs");
        await Click("FocusMap");
        await Click("PreferFolders");
        Shot("atlas-dark", 1280, 655);
        Layout(1200, 770);
        await Click("FocusMap");
        await Click("ExitDemo");
        await Click("Demo");
        Shot("changes-dark");
        await Click("TabHistory");
        Shot("history-dark");
        ExplorerPreview("explorer-dark");
        shell.Close();

        Ui.ApplyTheme(false);
        await Start(true);
        await Click("TabSettings");
        Expect(AutomationProperties.GetName(Id<Button>("ThemeDark")).Contains("已选中"), "dark selection after restart");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Click("ThemeLight");
            Expect(Ui.IsDark && Text("无法保存外观设置"), "write failure restores theme and reports it");
        }
        Expect(store.Settings().DarkMode, "failed write preserves saved theme");
        await Click("ThemeLight");
        CheckPalette(false);
        Expect(!store.Settings().DarkMode && store.Settings().Daily.ContainsKey("legacy"), "light persisted with previous settings");
        ExplorerPreview("explorer-light");
        shell.Close();

        Ui.ApplyTheme(true);
        await Start(false);
        await Click("TabSettings");
        Expect(AutomationProperties.GetName(Id<Button>("ThemeLight")).Contains("已选中"), "light selection after restart");
        bool closed = false;
        shell.Closed += (_, _) => closed = true;
        Id<Button>("ThemeDark").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        shell.Close();
        for (int i = 0; !closed && i < 200; i++) await Task.Delay(10);
        Expect(closed && HistoryStore.StartupDarkMode(location), "closing immediately after a click preserves appearance");
        Ui.ApplyTheme(false);
        Console.WriteLine("Appearance UI PASS version, legacy settings, dark and light restarts, narrow layouts, write failure");
    }

    // This preview ends before the history path or any real volume is shown.
    static void AppearanceShot(string filename)
    {
        Layout(1200, 770);
        var panel = Id<Border>("Appearance");
        var end = panel.TranslatePoint(new Point(0, panel.ActualHeight), shell.Surface);
        var bmp = new RenderTargetBitmap(1200, (int)Math.Ceiling(end.Y) + 8, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(shell.Surface);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(Path.Combine(Output, filename + ".png"));
        png.Save(file);
    }

    static void ExplorerPreview(string filename)
    {
        // Synthetic data with stable mock identities. All commands go to test
        // receivers. No folder is created on the illustrated drive.
        var s = FolderDemo.Create()[0];
        s.Info = s.Info with { Volume = s.Info.Volume with { GuidPath = "test:map" } };
        var node = Node.Folder(s.FindFolder(@"创作素材\视频"));
        s.Folders[node.Index].Key = new(23);
        s.Folders[node.Index].Created = 45;
        var view = SpaceView.Build(s, 0, new BrowserQuery().Run(s));
        var map = new NestedMap(s, view, null, 3, true, false, _ => { }, _ => { }, _ => { },
            new TileMenu(CaptureClipboard, CaptureExplorer));
        map.Measure(new Size(1050, 570));
        map.Arrange(new Rect(0, 0, 1050, 570));
        map.UpdateLayout();
        var tile = map.Children.OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == @"Tile:创作素材\视频");
        MenuExplore(tile, ExplorerTarget.From(s, node));
        DrawMenuPreview(map, tile, filename);
    }
}
