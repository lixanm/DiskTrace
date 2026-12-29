using DiskTrace;
using DiskTrace.Core;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class Program
{
    static readonly string Output = Path.GetFullPath("work/ui");
    static MainWindow shell = null!;
    static int checks;
    static void Expect(bool pass, string label)
    {
        if (!pass) throw new InvalidDataException(label);
        checks++;
    }

    [STAThread]
    static int Main(string[] args)
    {
        Directory.CreateDirectory(Output);
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (args.Contains("--icon")) { WriteApplicationIcon(); return 0; }
        if (args.Contains("--preview-motion")) { WriteReplayPreview(); return 0; }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var frame = new DispatcherFrame();
        int code = 0;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            string home = Path.Combine(Output, "test-" + Guid.NewGuid().ToString("N"));
            try { await Run(args, home); }
            catch (Exception e) { Console.Error.WriteLine(e); code = 1; }
            finally
            {
                frame.Continue = false;
                if (Path.GetDirectoryName(Path.GetFullPath(home)) == Output && Path.GetFileName(home).StartsWith("test-")
                    && Directory.Exists(home) && !File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint))
                    Directory.Delete(home, true);
            }
        }));
        Dispatcher.PushFrame(frame);
        return code;
    }

    static void WriteApplicationIcon()
    {
        var source = new BitmapImage(new Uri(Path.GetFullPath("artwork/DiskTrace.png")));
        if (source.PixelWidth != source.PixelHeight || source.PixelWidth < 256)
            throw new InvalidDataException("Expected a square icon source at least 256 px wide.");
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        var images = new List<byte[]>();
        foreach (int n in sizes)
        {
            // Render each resolution from the original, never from a previous icon.
            double scale = (double)n / source.PixelWidth;
            var bmp = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (bmp.PixelWidth != n || bmp.PixelHeight != n)
                throw new InvalidDataException($"Unexpected frame size for {n}px.");
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var buffer = new MemoryStream();
            png.Save(buffer);
            images.Add(buffer.ToArray());
        }
        using var ico = new BinaryWriter(File.Create("src/DiskTrace/DiskTrace.ico"));
        ico.Write((ushort)0); ico.Write((ushort)1); ico.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        for (int j = 0; j < images.Count; j++)
        {
            byte n = unchecked((byte)sizes[j]);
            ico.Write(n); ico.Write(n); ico.Write((ushort)0); ico.Write((ushort)1); ico.Write((ushort)32);
            ico.Write(images[j].Length); ico.Write(offset); offset += images[j].Length;
        }
        foreach (var image in images) ico.Write(image);
    }

    static IEnumerable<DependencyObject> All(DependencyObject parent)
    {
        yield return parent;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var d in All(VisualTreeHelper.GetChild(parent, i))) yield return d;
    }

    static IEnumerable<T> Elements<T>() => All(shell.Surface).OfType<T>();
    static T Id<T>(string id) where T : DependencyObject => Elements<T>()
        .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id) ?? throw new Exception("Missing id " + id);
    static bool Text(string expected) => Elements<TextBlock>().Any(t => t.Text.Contains(expected));
    static Button Named(string name) => Elements<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == name) ?? throw new Exception("Missing button " + name);

    static async Task Idle()
    {
        for (int i = 0; i < 2000; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!shell.Working) break;
            await Task.Delay(5);
        }
        Expect(!shell.Working, "UI busy timeout");
        Layout(1200, 770);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task Click(string name, bool byName = false)
    {
        var button = byName ? Named(name) : Id<Button>(name);
        Expect(button.IsEnabled, name + " enabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
    }

    static void Layout(int width, int height)
    {
        shell.SetViewport(width, height);
        var root = (FrameworkElement)shell.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    static void Shot(string name, int w = 1200, int h = 770, double zoom = 1)
    {
        Layout(w, h);
        var bitmap = new RenderTargetBitmap((int)Math.Round(w * zoom), (int)Math.Round(h * zoom), 96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
        bitmap.Render(shell.Surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(Output, name + ".png"));
        encoder.Save(stream);
        Console.WriteLine($"render {name} {w}x{h} @ {zoom:P0}");
    }

    static void VerifyCapacityPanels()
    {
        var v = Volumes.GetAll().First(x => x.Supported && x.Space.Valid) with { Label = "" };
        var time = DateTimeOffset.Now;
        var metrics = shell.CapacityPanel(v, null, time);
        var preview = new Border { Width = 598, Background = Brushes.White, Padding = new Thickness(20), Child = metrics };
        preview.Measure(new Size(preview.Width, double.PositiveInfinity));
        preview.Arrange(new Rect(new Point(), preview.DesiredSize));
        preview.UpdateLayout();
        var texts = All(metrics).OfType<TextBlock>().Select(x => x.Text).ToArray();
        foreach (long? value in new[] { v.Space.Total, v.Space.Used, v.Space.Free, v.Layout?.ExtentBytes, v.Layout?.DiskBytes })
        {
            if (value == null) continue;
            Expect(texts.Contains(Format.Bytes(value)) &&
                texts.Any(t => t.Contains(Format.GiB(value)) && t.Contains(Format.GB(value))), "byte, decimal and binary readouts agree");
        }
        int height = (int)Math.Ceiling(preview.ActualHeight);
        var bitmap = new RenderTargetBitmap(598, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(preview);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(Output, "capacity.png"))) encoder.Save(stream);
        var past = v with { Layout = null, Space = new(1L << 40, 1L << 39) };
        var scan = new ScanInfo { Volume = past, Sample = time.AddDays(-2), Allocated = 128 };
        var historical = shell.CapacityPanel(past, scan);
        foreach (int width in new[] { 444, 570, 610 })
        {
            historical.Measure(new Size(width, double.PositiveInfinity));
            historical.Arrange(new Rect(0, 0, width, historical.DesiredSize.Height));
            historical.UpdateLayout();
            var labels = All(historical).OfType<TextBlock>().ToArray();
            Expect(labels.Any(t => t.Text == Format.Bytes(past.Space.Total) && t.ActualWidth > 100)
                && labels.Any(t => t.Text == Format.Bytes(past.Space.Used))
                && !labels.Any(t => t.Text.StartsWith("整块磁盘 0"))
                && labels.Any(t => t.Text.Contains("没有取得单一磁盘")), "old snapshot retains its own exact values and no invented device");
        }
        Console.WriteLine("Capacity UI PASS exact device and volume byte strings, both units, historical fallback");
    }

    static async Task Run(string[] args, string home)
    {
        if (args.Contains("--appearance"))
        {
            CheckLongPaths();
            await AppearanceWorkflow(home);
            Console.WriteLine($"Appearance PASS {checks} assertions");
            return;
        }
        TreeLayout();
        CheckMotionGeometry();
        CheckLongPaths();
        var store = new HistoryStore(home);
        shell = new MainWindow(store, writeClipboard: CaptureClipboard);
        Layout(1200, 770);
        await shell.InitializeAsync();
        await Idle();
        Expect(shell.Ready, "home initialization " + string.Join(",", Elements<TextBlock>().Select(x => x.Text)));
        VerifyCapacityPanels();
        Shot("home");
        Shot("home150", 853, 444, 1.5);
        Layout(1200, 770);
        Expect(Id<Button>("Scan").IsEnabled && Text("空闲空间"), "real volume");
        await Click("Demo");
        Expect(Text("剪辑缓存") && Text("20 GB") && Text("+12 GB") && Text("+2 GB"), "C01 header and positive U");
        Shot("changes");
        Shot("changes720", 1280, 660);
        Shot("changes150", 853, 444, 1.5);
        Layout(1200, 770);
        await Click("Group:Users\\林舟\\Downloads");
        await Click("MarkGroup");
        Expect(Text("待调查 15 GB") && Text("已知 6 GB") && Text("+2 GB") && Text("+18 GB"), "I09 known total");
        Shot("marked");
        await Click("Known");
        Expect(Text("素材包.zip"), "known item");
        await Click("MarkGroup");
        Expect(Text("待调查 21 GB") && Text("已知 0 B"), "undo");
        await Click("全部", true);
        await Click("Group:Users\\林舟\\Downloads");
        await Click("MarkGroup");
        await Click("Group:Users\\林舟\\AppData\\Local\\光影剪辑\\Cache");
        await Click("Residual");
        Expect(Text("减去文件净变化") && Text("2,000,000,000 B"), "gap equation");
        Shot("gap");
        await Click("Residual");
        await Click("ViewFolder");
        Expect(Text("Cache") && Text("已分配"), "path crosslink");
        Shot("cache");
        await Click("TabUsage");
        await Click("C:", true);
        Expect(Text("128 GB"), "large stable game");
        Expect(Id<NestedMap>("Treemap").RenderedDepth >= 3, "visible nested folder levels");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 16, "all directories, including skipped, in one list");
        Shot("usage");
        await Click("MapLess");
        Expect(Text("2 层") && Id<NestedMap>("Treemap").RenderedDepth == 2, "reduce map depth");
        await Click("MapMore");
        await Click("FocusMap");
        Expect(Text("退出大图") && !Text("卷总容量"), "expanded canvas");
        Shot("map-large", 1550, 910);
        Layout(1200, 770);
        await Click("FocusMap");
        await Click("SideItems");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 6, "immediate level");
        Expect(Id<Button>("ItemOrder").IsEnabled, "sort current directory");
        await Click("Tile:Games");
        await Click("进入目录", true);
        await Click("返回上层  Alt+↑", true);
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 6, "remember current layer tab");
        await Click("SideFolders");
        await Click("OpenCatalog");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 16 && Text("128,000,000,000 B"), "open complete catalog");
        Shot("folders", 1400, 910);
        Layout(1200, 770);
        Id<TextBox>("FolderSearch").Text = @"林舟\AppData\Local\光影剪辑\Cache";
        await Click("FindFolders");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 1 && Text("剪辑缓存"), "nested directory filter");
        await Click("Order:Logical");
        await Click("进入目录", true);
        await Click("返回上层  Alt+↑", true);
        Expect(Id<TextBox>("FolderSearch").Text == @"林舟\AppData\Local\光影剪辑\Cache"
            && Id<DirectoryList>("SpaceList").Items.Count == 1 && Text("逻辑大小 ↓"), "restore filter, order and catalog after drill");
        await Click("清除文件夹筛选", true);
        Expect(Id<TextBox>("FolderSearch").Text.Length == 0 && Id<DirectoryList>("SpaceList").Items.Count == 16,
            "clearing folder filter restores full catalog: " + string.Join(" / ", Elements<TextBlock>().Select(t => t.Text).Take(55)));
        await Click("Order:Name");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 16 && Text("名称与上级路径 ↑"),
            "sort includes skipped entries: " + string.Join(" / ", Elements<TextBlock>().Select(t => t.Text).Take(55)));
        if (args.Contains("--stress-catalog"))
        {
            for (int i = 0; i < 30; i++)
            {
                Id<TextBox>("FolderSearch").Text = @"林舟\AppData\Local\光影剪辑\Cache";
                await Click("FindFolders");
                await Click("Order:Logical");
                await Click("进入目录", true);
                await Click("返回上层  Alt+↑", true);
                Expect(Id<DirectoryList>("SpaceList").Items.Count == 1, "filtered state " + i);
                await Click("清除文件夹筛选", true);
                Expect(Id<TextBox>("FolderSearch").Text.Length == 0 && Id<DirectoryList>("SpaceList").Items.Count == 16,
                    $"clear filter {i}: " + string.Join(" / ", Elements<TextBlock>().Select(t => t.Text).Take(55)));
                await Click("Order:Name");
                Expect(Id<DirectoryList>("SpaceList").Items.Count == 16 && Text("名称与上级路径 ↑"),
                    $"sort after clear {i}: " + string.Join(" / ", Elements<TextBlock>().Select(t => t.Text).Take(55)));
            }
            Console.WriteLine("Catalog stress PASS 30 filter, order, drill, back, clear and re-sort cycles");
        }
        await Click("CloseCatalog");
        await Click("Tile:Games");
        await Click("CapacityUnit");
        Expect(Text("465.661 GiB") && Text("119.209 GiB") && Text("128,000,000,000 B"), "binary labels keep exact bytes");
        await Click("CapacityUnit");
        Shot("usage150", 853, 444, 1.5);
        Layout(1200, 770);
        await Click("Recent");
        Expect(Text("镜头01.proxy") && !Text("世界地图.pak"), "recent");
        Shot("recent");
        int switches = args.Contains("--stress-catalog") ? 31 : 1;
        for (int i = 0; i < switches; i++)
        {
            if (i > 0)
            {
                await Click("TabUsage");
                Expect(Text("镜头01.proxy"), "recent view retained");
                Layout(i % 2 == 0 ? 853 : 1280, i % 2 == 0 ? 444 : 655);
            }
            await Click("TabHistory");
            Expect(Text("磁盘时光机"), $"I07 history page after tab click {i}, {shell.Surface.RenderSize}: " +
                string.Join(" / ", Elements<TextBlock>().Select(t => t.Text).Take(35)));
        }
        if (switches > 1) Console.WriteLine("History stress PASS 30 tab and viewport changes");
        Shot("history");
        Shot("history150", 853, 444, 1.5);
        foreach (var (w, h) in new[] { (720, 400), (853, 444), (1280, 655), (1200, 770) })
        {
            Layout(w, h);
            var preview = Id<SpaceMap>("Treemap");
            var player = Id<Button>("Play");
            var area = preview.TransformToAncestor(shell.Surface).TransformBounds(new Rect(preview.RenderSize));
            var controls = player.TransformToAncestor(shell.Surface).TransformBounds(new Rect(player.RenderSize));
            Expect(area.Bottom <= h && area.Top > controls.Bottom && controls.Top >= 0 && area.Width > 220,
                $"transport and preview visible together at {w}x{h} bounds={area} controls={controls}");
        }
        Layout(1200, 770);
        await CheckPlayback();
        await Click("TabChanges");
        Expect(Text("待调查 22 GB"), "I09 pair scope");
        await Click("TabHistory");
        await Click("FindBySpace");
        Id<TextBox>("TargetGB").Text = "100";
        await Click("SearchSpace");
        Expect(Text("超出已记录范围") && Text("82 GB"), "I08 limits");
        Shot("find");
        await Click("Use:" + DemoData.Samples()[1].Info.ShortStamp);
        Expect(Text("空闲空间减少 20 GB"), "I08 result");
        await Click("TabChanges");
        Expect(Text("待调查 15 GB") && Text("已知 6 GB") && Text("+2 GB"), "I09 return to original pair");
        await Click("Known");
        await Click("MarkGroup");
        Expect(Text("待调查 21 GB") && Text("已知 0 B") && Text("+18 GB"), "I09 undo after changing pairs");
        await Click("TabSettings");
        Shot("settings");
        await Click("ExitDemo");
        Expect(Text("空闲空间") && !Text("剪辑缓存") && store.List().Records.Count == 0, "exit demo isolated");
        await Click("Preview:Usage");
        var rich = Id<NestedMap>("Treemap");
        CheckFolderMenus();
        var directoryCount = FolderDemo.Create()[0].Folders.Count;
        Expect(rich.RenderedDepth == 3 && rich.VisibleCount >= 22, "multiple levels at a glance");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == directoryCount, "all descendants plus the unread folder");
        Shot("overview", 1440, 940);
        Shot("overview720", 1280, 655);
        Layout(1200, 770);
        await Click("FocusMap");
        Expect(Text("模拟数据"), "expanded map still identifies simulation");
        await CheckWindowMap();
        Shot("atlas", 1610, 945);
        Layout(1200, 770);
        Expect(!Text("场景.pak"), "leaf folders drawn as large single blocks");
        await Click("PreferFolders");
        Expect(Text("场景.pak"), "show files inside folders on demand");
        await Click("MapMore");
        Shot("atlas4", 1610, 945);
        Layout(1200, 770);
        await Click("MapLess");
        await Click("PreferFolders");
        await Click("FocusMap");
        await Click(@"Tile:创作素材\视频");
        Expect(Text(@"D:\创作素材\视频") && Text("151,000,000,000 B"), "child selection shows exact subtree");
        await Click("进入目录", true);
        Expect(Text("外景") && Text("航拍"), "nested drill");
        Shot("zoom", 1350, 855);
        Layout(1200, 770);
        await Click("返回上层  Alt+↑", true);
        Expect(Text(@"D:\创作素材\视频"), "restore nested selection");
        await Click("OpenCatalog");
        Shot("catalog", 1440, 940);
        Shot("catalog150", 853, 444, 1.5);
        Expect(Id<DirectoryList>("SpaceList").ActualHeight >= 190 && Text("模拟数据")
            && Id<Button>("CapacityDetails").IsEnabled, "large folder table and accessible capacity at 150%");
        Layout(1200, 770);
        Id<TextBox>("FolderSearch").Text = "空文件夹";
        await Click("FindFolders");
        Expect(Text("0 B") && Id<DirectoryList>("SpaceList").Items.Count == 1, "empty folder remains visible");
        Id<TextBox>("FolderSearch").Text = "系统保留目录";
        await Click("FindFolders");
        Expect(Text("未读取") && Text("未知"), "missing size kept separate from zero");
        await Click("ExitDemo");
        Expect(store.List().Records.Count == 0, "extra demo leaves real history untouched");
        Console.WriteLine("Nested map PASS depth, focus, complete catalog, path/size, navigation, unread and empty folders");
        await RealWorkflow(home, store);
        shell.Close();
        await LargeCatalog(home);
        shell.Close();
        await ResidualWorkflow(home);
        shell.Close();
        await AppearanceWorkflow(home);
        Console.WriteLine($"UI PASS {checks} assertions");
    }

    static async Task LargeCatalog(string home)
    {
        const int count = 20000;
        var store = new HistoryStore(Path.Combine(home, "catalog-data"));
        var now = DateTimeOffset.UtcNow;
        var volume = Volumes.GetAll().First(v => v.Supported);
        var snapshot = new Snapshot(new ScanInfo { Volume = volume, Start = now, End = now, Sample = now, Scope = "catalog:synthetic" });
        for (int i = 1; i <= count; i++)
        {
            int dir = snapshot.AddFolder(0, $"项目-{i:D5}");
            snapshot.Add(dir, "样本", new FileRow { Key = new((ulong)i), Size = i * 4096L, Logical = i, Links = 1 });
        }
        snapshot.Seal(default);
        store.Publish(snapshot);
        shell = new MainWindow(store);
        Layout(1200, 770);
        await shell.InitializeAsync();
        await Idle();
        await Click("OpenCatalog");
        DirectoryList rows = Id<DirectoryList>("SpaceList");
        Expect(rows.Items.Count == count && Elements<ListBoxItem>().Count() < 100, "20k virtualized rows without eager controls");
        rows.SelectedIndex = count - 1;
        rows.ScrollIntoView(rows.SelectedItem);
        await Idle();
        Expect(rows.ItemContainerGenerator.ContainerFromIndex(count - 1) != null && Text("项目-00001"), "last of 20k reachable");
        Id<TextBox>("FolderSearch").Text = "项目-095";
        await Click("FindFolders");
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 100, "large list filter");
        // Both inputs are delivered before the dispatcher can resume the first query.
        var clear = Named("清除文件夹筛选");
        var order = Id<Button>("Order:Name");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        order.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        Expect(Id<DirectoryList>("SpaceList").Items.Count == count && Text("名称与上级路径 ↑")
            && Id<TextBox>("FolderSearch").Text.Length == 0, "latest sorting retains in-flight clear");
        Id<TextBox>("FolderSearch").Text = "项目-199";
        var find = Id<Button>("FindFolders");
        var reverse = Id<Button>("Order:Name");
        find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        Expect(Id<DirectoryList>("SpaceList").Items.Count == 100 && Text("名称与上级路径 ↓")
            && Id<TextBox>("FolderSearch").Text == "项目-199", "latest sorting retains in-flight filter");
        Console.WriteLine("Large catalog UI PASS 20,000 rows, recycled controls, last item, immediate search/clear and sorting");
    }

    static void TreeLayout()
    {
        var s = new Snapshot(new ScanInfo { Volume = DemoData.Volume });
        for (int i = 1; i <= 1000; i++)
            s.Add(0, $"node-{i:D4}", new FileRow { Size = i * 1024, Key = new((ulong)i), Created = 12, Links = 1 });
        s.Add(0, "empty", new FileRow { Size = 0, Key = new(1001) });
        s.Add(0, "unknown", new FileRow { Size = -1, Key = new(1002) });
        s.Add(0, "alias", new FileRow { Size = 1024, Key = new(1), Created = 12, Links = 2 });
        s.Seal(default);
        var nodes = new BrowserQuery().Run(s);
        var view = SpaceView.Build(s, 0, nodes);
        var level = view.Levels[0];
        foreach (Rect surface in new Rect[] { new(0, 0, 900, 350), new(38, 12, 374, 1101), new(13, 20, 98, 99) })
        {
            double area = surface.Width * surface.Height;
            var blocks = NestedMap.Blocks(s, level, area, 1);
            var remainder = blocks.Single(t => t.Node == null);
            Expect(blocks.Sum(t => t.Bytes) == s.Root.Allocated && blocks.All(t => t.Bytes > 0), "nested map byte conservation");
            var shown = blocks.Where(t => t.Node != null).Select(t => t.Node!.Value).ToHashSet();
            var rest = new MapRemainder(0, shown).Read(s, default);
            Expect(remainder.OtherCount == rest.Count && shown.Count + rest.Count == 1000
                && rest.Sum(n => n.Credited(s)) == remainder.Bytes, "nested group has every remaining byte and excludes aliases");
            var rectangles = new List<Rect>();
            bool valid = true;
            NestedMap.Place(blocks, surface, (item, region) =>
            {
                double proportion = region.Width * region.Height / area;
                valid &= Math.Abs(proportion - item.Bytes / (double)s.Root.Allocated) < 1e-10;
                valid &= region.Left >= surface.Left - 1e-9 && region.Top >= surface.Top - 1e-9
                    && region.Right <= surface.Right + 1e-9 && region.Bottom <= surface.Bottom + 1e-9;
                valid &= rectangles.All(rect => { var overlap = Rect.Intersect(rect, region);
                    return overlap.IsEmpty || overlap.Width * overlap.Height < 1e-7; });
                rectangles.Add(region);
            });
            Expect(valid && rectangles.Count == blocks.Count, "nested proportional area, containment and no overlap");
        }
        foreach (bool stable in new[] { false, true })
        {
            const double area = 900 * 350;
            var tiles = SpaceMap.Tiles(s, nodes, s.Root.Allocated, area, stable);
            var grouped = tiles.Single(t => t.Item == null);
            Expect(tiles.Sum(t => t.Size) == s.Root.Allocated && tiles.All(t => t.Size > 0), "map total and positive areas");
            Expect(grouped.Start + grouped.Members == 1000 && grouped.Start == (stable ? 14 : 30), "exclude alias, zero and unknown");
            Expect(nodes.GetRange(grouped.Start, grouped.Members).Sum(n => n.Credited(s)) == grouped.Size, "small group membership");
            var drawn = new List<Rect>();
            var partition = new ReplayLayout();
            var bounds = new Rect(0, 0, 900, 350);
            partition.Set(tiles.Select(t => (ReplayLayout.Id.Of(s, t.Item), t)).ToList(), bounds);
            partition.Seek(1, bounds);
            foreach (var cell in partition.Cells)
            {
                var tile = cell.Tile;
                var rect = cell.Bounds;
                double fraction = rect.Width * rect.Height / area;
                Expect(Math.Abs(fraction - tile.Size / (double)s.Root.Allocated) < 1e-10, "tile area proportional to credited bytes");
                Expect(drawn.All(old => { var overlap = Rect.Intersect(old, rect); return overlap.IsEmpty || overlap.Width * overlap.Height < 1e-7; }), "tiles do not overlap");
                drawn.Add(rect);
            }
            Expect(drawn.Count == tiles.Count, "all tiles drawn");
        }
        var mixed = new Snapshot(new ScanInfo { Volume = DemoData.Volume });
        for (int i = 1; i <= 120; i++)
            mixed.Add(0, $"large-{i}", new FileRow { Key = new((ulong)i), Size = 500000, Links = 1 });
        for (int i = 1; i <= 120; i++)
        {
            int dir = mixed.AddFolder(0, $"nested-{i}");
            mixed.Add(dir, "data", new FileRow { Key = new(1000 + (ulong)i), Size = i * 4096L, Links = 1 });
        }
        mixed.Seal(default);
        var root = SpaceView.Build(mixed, 0, new BrowserQuery().Run(mixed)).Levels[0];
        Expect(root.Largest.All(n => !n.Directory) && root.Directories.Count == 96, "separate candidate list despite larger files");
        var groups = NestedMap.Blocks(mixed, root, 800000, 1, true);
        Expect(groups.Sum(t => t.Bytes) == mixed.Root.Allocated && groups.Count(t => t.Node?.Directory == true) > 30,
            "folder priority preserves totals and displays directories when large files dominate");
        var visible = groups.Where(t => t.Node != null).Select(t => t.Node!.Value).ToHashSet();
        foreach (var kind in new[] { MapItems.Files, MapItems.Folders })
        {
            var part = groups.Single(t => t.Kind == kind);
            var items = new MapRemainder(0, visible, kind).Read(mixed, default);
            Expect(part.Bytes == items.Sum(n => n.Credited(mixed)) && part.OtherCount == items.Count
                && items.All(n => n.Directory == (kind == MapItems.Folders)), "folder-priority grouped contents match tile");
        }
        Console.WriteLine("Treemap PASS tile area, no overlap, aliases, small item grouping, folder priority and totals");
    }

    static async Task RealWorkflow(string home, HistoryStore store)
    {
        shell.Close();
        string root = Path.Combine(home, "isolated-scan");
        string group = Path.Combine(root, "磁盘测试");
        Directory.CreateDirectory(group);
        // The runner's checkout can live on a different volume from Windows.
        var fixtureVolume = Volumes.GetAll().Single(volume =>
            string.Equals(volume.Root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase));
        Expect(fixtureVolume.Supported, "isolated UI test directory must be on a supported NTFS volume");
        store.Save(new() { SelectedVolume = fixtureVolume.Key });
        string sample = Path.Combine(group, "真实样本.dat");
        File.WriteAllBytes(sample, new byte[8192]);
        for (int i = 0; i < 31; i++) File.WriteAllBytes(Path.Combine(group, $"小样本-{i:D2}.bin"), new byte[4096]);
        bool hold = false;
        using var gate = new ManualResetEventSlim();
        Snapshot Read(VolumeScanner reader, Volume v, string trigger)
        {
            if (hold) gate.Wait(TimeSpan.FromSeconds(12));
            return reader.ScanCore(v, root, trigger);
        }
        async Task Open()
        {
            shell = new MainWindow(store, Read);
            Layout(1200, 770);
            await shell.InitializeAsync();
            await Idle();
        }
        await Open();
        await Click("Scan");
        Expect(Text("已保存第一份记录") && Text("磁盘测试") && store.List().Records.Count == 1, "first capture");
        Shot("actual-first");
        var v = store.List().Records.Single().Info.Volume;
        Expect(v.Key == fixtureVolume.Key, "saved scan belongs to the fixture volume");
        Expect(Text(Format.Bytes(v.Space.Used)) && Text(Format.Bytes(v.Space.Free))
            && Text(Format.Bytes(v.Space.Total)), "all volume byte values on usage page");
        if (v.Layout?.DiskBytes != null)
            Expect(Text(Format.Bytes(v.Layout.DiskBytes)), "device byte value on usage page");
        await Click("进入目录", true);
        Expect(Text("真实样本.dat") && Text("32 项"), "drill-down");
        var combined = Elements<Button>().Single(b => AutomationProperties.GetName(b).StartsWith("其他 2 项 ", StringComparison.Ordinal));
        combined.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        Expect(Text("其他项目") && Text("2 项"), "open grouped small tiles");
        await Click("返回上层  Alt+↑", true);
        Expect(Text("32 项"), "return to pre-aggregation list");
        var list = Id<DirectoryList>("SpaceList");
        Expect(list.Items.Count == 32 && VirtualizingPanel.GetIsVirtualizing(list), "all items in scrollable list");
        list.SelectedIndex = list.Items.Count - 1;
        list.ScrollIntoView(list.SelectedItem);
        await Idle();
        Expect(list.ItemContainerGenerator.ContainerFromIndex(31) != null && Text("小样本-30.bin"), "last row is reachable");
        Expect(Text("4,096 B"), "last file exact allocation");
        await Click("返回上层  Alt+↑", true);
        Id<TextBox>("Search").Text = "真实样本";
        await Click("搜索整个记录", true);
        Expect(Text("真实样本.dat") && Text("1 项"), "search from root");
        await Click("清除筛选", true);
        await Click("TabSettings");
        await Click("ThemeDark");
        await Click("开启每日记录", true);
        Expect(Text("下次检查") && store.Settings().Daily.Single().Value.Enabled && store.Settings().DarkMode,
            "changing scan schedule keeps theme");
        Shot("actual-settings");
        await Click("暂停", true);
        Expect(Text("已暂停") && store.Settings().Daily.Single().Value.Paused, "pause");
        await Click("继续", true);
        await Click("关闭每日记录", true);
        Expect(!store.Settings().Daily.Single().Value.Enabled, "disable");
        await Click("ThemeLight");
        Expect(!store.Settings().DarkMode && !store.Settings().Daily.Single().Value.Enabled, "theme changes keep daily plan");
        shell.Close();
        await Open();
        Expect(Text("已保存第一份记录") && store.List().Records.Count == 1, "restored baseline");
        using (var append = new FileStream(sample, FileMode.Append, FileAccess.Write)) append.Write(new byte[8192]);
        await Click("Scan");
        Expect(Text("真实样本.dat") && Text("+8.19 KB") && Text("主要变化") && store.List().Records.Count == 2, "second capture");
        Shot("actual-second");
        await Click("MarkGroup");
        Expect(Text("已知 8.19 KB") && Id<Button>("Scan").IsEnabled, "mark keeps rescan enabled");
        shell.Close();
        await Open();
        Expect(Text("已知 8.19 KB") && Text("主要变化"), "reopen last pair and known set");
        hold = true;
        Id<Button>("Scan").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(1200, 770);
        Expect(Text("主要变化") && Id<Button>("CancelScan").IsEnabled, "old report stays visible");
        Shot("progress");
        Id<Button>("CancelScan").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        gate.Set();
        await Idle();
        Expect(Text("已取消扫描") && Id<Button>("Scan").IsEnabled && store.List().Records.Count == 2, "cancel keeps history");
        Expect(new FileInfo(sample).Length == 16384, "source unchanged");
        Console.WriteLine("NTFS UI PASS first, drill down, virtualized scroll, search, daily settings, restart, rescan, mark, cancel");

        shell.Close();
        var prefs = Path.Combine(home, "preferences.json");
        File.WriteAllText(prefs, """{"Daily":null}""");
        await Open();
        Expect(Text("已停用每日记录"), "invalid preferences disable scheduled scans");
        Expect(File.ReadAllText(prefs) == """{"Daily":null}""", "no automatic overwrite after damaged preferences");
        // Damaged preferences reset the selection to the system drive.
        if (fixtureVolume.Root != Volumes.SystemRoot)
        {
            shell.Close();
            store.Save(new() { SelectedVolume = fixtureVolume.Key });
            await Open();
        }
        Expect(Text("已知 8.19 KB"), "invalid preferences do not mask healthy records");
        shell.Close();
        store.Save(new() { SelectedVolume = fixtureVolume.Key });
        File.WriteAllText(Directory.EnumerateFiles(home, "*.known").Single(), "{");
        await Open();
        Expect(Text("已知标记无法读取") && Text("待调查 8.19 KB") && Text("主要变化"), "bad pair marks do not mask the report");
        await Click("MarkGroup");
        Expect(Text("已知 8.19 KB"), "repair pair marks on explicit user action");
        shell.Close();
        var start = store.List().Records.MinBy(x => x.Info.End)!.Info;
        using (var stream = File.OpenWrite(Path.Combine(home, start.Id.ToString("N") + ".dtr")))
            stream.SetLength(stream.Length - 5);
        await Open();
        Expect(Text("起点记录无法读取") && Text("磁盘测试") && !Text("主要变化"), "corrupted start permits viewing healthy end");
        Expect(store.List().Records.Count == 2, "failure never silently deletes a record");
        Console.WriteLine("UI recovery PASS damaged preferences, marks and comparison start leave healthy history accessible");
    }
}
