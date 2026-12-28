using DiskTrace;
using DiskTrace.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

internal static partial class Program
{
    static async Task CheckWindowMap()
    {
        CheckCrowdedLabels();
        void CheckSize(int width, int height, bool print = false)
        {
            Layout(width, height);
            var map = Id<NestedMap>("Treemap");
            var bounds = map.TransformToAncestor(shell.Surface).TransformBounds(new Rect(map.RenderSize));
            var ratio = bounds.Width * bounds.Height / (width * (double)height);
            Expect(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= width && bounds.Bottom <= height,
                "focused map contained in client area");
            Expect(bounds.Width >= width - 6 && bounds.Height >= height - 44 && ratio > .88,
                $"map fills viewport {width}x{height}, got {bounds}");
            Expect(Elements<ScrollViewer>().All(sc => sc.ScrollableHeight < .1 && sc.ScrollableWidth < .1),
                "no scrollbars needed to see focused chart");
            Expect(!Elements<Button>().Any(b => AutomationProperties.GetAutomationId(b) is "TabUsage" or "CapacityDetails" or "Recent")
                && !Elements<DirectoryList>().Any(), "no page chrome or lists over the map");
            var exit = Id<Button>("FocusMap");
            var rect = exit.TransformToAncestor(shell.Surface).TransformBounds(new Rect(exit.RenderSize));
            Expect(rect.Right <= width && rect.Left > 0 && rect.Bottom <= bounds.Top && rect.Height >= 25,
                "exit remains visible without overlap");
            Expect(!All(map).OfType<Viewbox>().Any() && !All(map).OfType<System.Windows.Shapes.Path>().Any(),
                "all map tiles use text only");
            if (print) Console.WriteLine($"Map viewport PASS {width}x{height} canvas={bounds.Width:0}x{bounds.Height:0} coverage={ratio:P2}");
        }

        foreach ((int w, int h) in new[] { (720, 400), (853, 444), (1188, 640), (1280, 655), (1610, 945), (1920, 1000) })
            CheckSize(w, h, true);
        Shot("atlas150", 853, 444, 1.5);
        Shot("atlas720", 1280, 655);
        CheckSize(1200, 770);
        CheckFolderMenus();
        await Click(@"Tile:创作素材\视频");
        Expect(Text("151,000,000,000 B") && Text("视频"), "selected name and byte count on one-line toolbar");
        await Click("MapCatalog");
        Expect(Text("返回分布图") && Id<DirectoryList>("SpaceList").Items.Count == 32, "expanded map can open full catalog");
        await Click("CloseCatalog");
        CheckSize(1200, 770);
        Expect(Text("151,000,000,000 B"), "return from catalog retains selection");
        await Click("MapSearch");
        Expect(Id<TextBox>("Search").IsEnabled, "full-map search opens");
        CheckSize(1200, 770);
        Expect(shell.MapShortcut(Key.Escape, ModifierKeys.None), "close search first");
        await Idle();
        CheckSize(1200, 770);
        Expect(!Elements<TextBox>().Any() && Text("151,000,000,000 B"), "closing search preserves selection");
        Expect(shell.MapShortcut(Key.F, ModifierKeys.Control), "full-map Ctrl+F");
        await Idle();
        Id<TextBox>("Search").Text = "湖光";
        await Click("搜索整个记录", true);
        Expect(Text("湖光.mov") && Text("1 项"), "full-map search results");
        await Click("返回上层  Alt+↑", true);
        CheckSize(1200, 770);

        async Task Drill(string path)
        {
            var tile = Id<Button>("Tile:" + path);
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
            await Idle();
            Expect(Id<Button>("MapUp").IsEnabled && Id<Button>("MapRoot").IsEnabled, "double-click enters folder in focused mode");
        }
        await Drill(@"创作素材\视频");
        CheckSize(853, 444);
        MenuCopy(Id<Button>(@"Tile:创作素材\视频\外景"), @"D:\创作素材\视频\外景");
        Expect(Text("外景") && Text("航拍"), "drilled folder remains enlarged");
        Shot("atlas-zoom", 1188, 640);
        Expect(Id<Button>("MapParent").IsEnabled && Text("创作素材"), "parent breadcrumb in a nested view");
        await Click("MapUp");
        CheckSize(1200, 770);
        Expect(Text("151,000,000,000 B"), "back restores child selection in focused mode");
        Expect(shell.MapShortcut(Key.Escape, ModifierKeys.None), "Esc leaves big map");
        await Idle();
        Expect(Text("卷总容量") && Id<DirectoryList>("SpaceList").Items.Count == 32
            && Text("151,000,000,000 B"), "restore layout and selection");
        Expect(shell.MapShortcut(Key.F11, ModifierKeys.None), "F11 opens");
        await Idle();
        CheckSize(1200, 770);
        Expect(shell.MapShortcut(Key.F11, ModifierKeys.None), "F11 restores");
        await Idle();
        Expect(Text("卷总容量") && Text("放大"), "normal page available after F11");
        await Click("Tile:创作素材");
        await Click("FocusMap");
        CheckSize(1200, 770);
        Console.WriteLine("Focused map PASS map-only window, text labels, resizing, navigation, search, catalog and restoration");
    }

    static void CheckCrowdedLabels()
    {
        // A highly skewed tree, using synthetic names and integer byte sizes.
        // Repeated year-month prefixes and compact numeric IDs test both scripts.
        var data = new Snapshot(new ScanInfo { Volume = DemoData.Volume, Scope = "test:captions" });
        const long mb = 1L << 20;
        void Folder(int parent, string name, long bytes)
        {
            int id = data.AddFolder(parent, name);
            data.Add(id, "payload.dat", new FileRow { Key = new((ulong)id), Size = bytes, Logical = bytes, Links = 1 });
        }
        int media = data.AddFolder(0, "Media Library");
        int images = data.AddFolder(media, "0002046018");
        Folder(images, "项目源文件", 8100 * mb);
        int cache = data.AddFolder(media, "2026-12-07");
        Folder(cache, "导出缓存", 1056 * mb);
        Folder(cache, "分片", 278 * mb);
        Folder(cache, "构建记录", 192 * mb);
        int reports = data.AddFolder(0, "报表存档");
        Folder(reports, "2026-12-03", 585 * mb + mb / 8);
        Folder(reports, "2026-12-05", 345 * mb + mb / 2);
        Folder(reports, "2026-12-09", 260 * mb + mb / 4);
        Folder(reports, "2026-12-11", 130 * mb);
        Folder(reports, "2026-12-21", 82 * mb);
        Folder(reports, "2026-12-22", 44 * mb);
        Folder(reports, "2026-12-30", 27 * mb);
        int backups = data.AddFolder(0, "备份");
        for (int i = 0; i < 145; i++) Folder(backups, $"record-{i:D4}", 5 * mb);
        Folder(0, "Publishing", 223 * mb);
        Folder(0, "资源", 168 * mb);
        Folder(0, "图片", 163 * mb);
        Folder(0, "临时", 75 * mb);
        Folder(0, "notes", 42 * mb);
        data.Seal(default);
        var view = SpaceView.Build(data, 0, new BrowserQuery().Run(data));
        var tiny = NestedMap.Blocks(data, view.Levels[backups], 16000, 2);
        Expect(tiny.Count == 1 && tiny[0].OtherCount == 145 && tiny[0].Bytes == 725 * mb,
            "dense cluster groups all 145 items, no inaccessible sliver");
        var dates = TileCaption.Layout("2026-12-28", "256 MiB", "#FFFFFF", 60, 96, false, false);
        var labels = ((StackPanel)dates.Text).Children.OfType<TextBlock>().ToList();
        Expect(labels[0].Text == "2026-\n12-28" && labels[1].Text == "256 MiB", "dates wrap on a separator");
        foreach ((int w, int h) in new[] { (784, 337), (1184, 598), (1610, 900) })
        {
            var map = new NestedMap(data, view, null, 3, true, false, _ => { }, _ => { }, _ => { }, new TileMenu(CaptureClipboard, CaptureExplorer));
            map.Measure(new Size(w, h));
            map.Arrange(new Rect(0, 0, w, h));
            map.UpdateLayout();
            var tiles = map.Children.OfType<Button>().ToList();
            Expect(tiles.Count > 14 && !All(map).OfType<Viewbox>().Any(), "dense all-text map");
            foreach (var tile in tiles)
            {
                var fields = All(tile).OfType<TextBlock>().ToList();
                if (tile.ActualWidth >= 64 && tile.ActualHeight >= 40)
                {
                    Expect(fields.Count >= 2, "name and size in " + AutomationProperties.GetName(tile));
                    Expect(fields[1].Text.Contains('B') && fields[1].ActualWidth > 0, "size unit visible");
                }
                Expect((tile.ToolTip as TextBlock)?.Text.Contains(" B ") == true, "full exact bytes for small blocks");
            }
            var row = tiles.First(b => AutomationProperties.GetAutomationId(b) == @"Tile:报表存档\2026-12-03");
            MenuCopy(row, @"C:\报表存档\2026-12-03");
            var groupedTile = tiles.FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Other:" + backups);
            if (groupedTile != null) MenuCopy(groupedTile, @"C:\备份");
            Expect(AutomationProperties.GetName(row).Contains("585.125 MiB"), "full-precision accessible label");
            if (w == 1184)
            {
                var image = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                image.Render(map);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream = File.Create(Path.Combine(Output, "label-study.png"));
                encoder.Save(stream);
            }
        }
        Console.WriteLine("Dense captions PASS numeric, Chinese/Latin, similar dates, narrow cells, accessible exact bytes");
    }
}
