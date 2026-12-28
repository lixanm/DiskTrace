using DiskTrace;
using DiskTrace.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class Program
{
    static List<(ReplayLayout.Id Key, SpaceMap.Tile Tile)> ReplayFrame(params int[] values)
    {
        string[] names = ["项目文件", "照片", "下载", "应用", "剪辑缓存", "视频", "工作资料", "归档"];
        return values.Select((n, i) => (Key: new ReplayLayout.Id(EntryKind.Folder, new((ulong)i + 1), 1, ""),
            Tile: new SpaceMap.Tile(Node.Folder(i + 1), names[i], n * 1_000_000_000L, SpaceMap.ColorAt(i))))
            .Where(x => x.Tile.Size > 0).OrderByDescending(x => x.Tile.Size).ToList();
    }

    static void CheckMotionGeometry()
    {
        var a = ReplayFrame(96, 72, 54, 30, 15);
        var b = ReplayFrame(35, 72, 0, 25, 81, 65);
        var c = ReplayFrame(6, 0, 0, 0, 0, 0, 43, 19);
        var grid = new ReplayLayout();
        var area = new Rect(0, 0, 463, 174);
        grid.Set(a, area);
        grid.Seek(1, area);
        var old = grid.Cells.ToDictionary(x => x.Key, x => x.Bounds);
        grid.Set(b, area);
        grid.Seek(0, area);
        Expect(grid.Cells.Where(x => x.Share > 0).All(x => old[x.Key] == x.Bounds), "transition starts at previous frame");
        bool Valid(Rect bounds)
        {
            var cells = grid.Cells.ToList();
            if (Math.Abs(cells.Sum(t => t.Share) - 1) > 1e-9) return false;
            foreach (var t in cells)
            {
                var r = t.Bounds;
                if (t.Opacity is < 0 or > 1 || r.X < -.0001 || r.Y < -.0001 ||
                    r.Right > bounds.Right + .0001 || r.Bottom > bounds.Bottom + .0001) return false;
                if (Math.Abs(r.Width * r.Height / bounds.Width / bounds.Height - t.Share) > 1e-9) return false;
                foreach (var other in cells.Where(x => x != t))
                {
                    var overlap = Rect.Intersect(r, other.Bounds);
                    if (!overlap.IsEmpty && overlap.Width * overlap.Height > 1e-8) return false;
                }
            }
            return true;
        }
        double previous = 0;
        for (int i = 0; i <= 120; i++)
        {
            grid.Seek(i / 120d, area);
            var newItem = grid.Cells.Single(x => x.Key.File.Low == 6);
            var gone = grid.Cells.Single(x => x.Key.File.Low == 3);
            Expect(Valid(area) && newItem.Share >= previous &&
                Math.Abs(newItem.Opacity + gone.Opacity - 1) < .00001, "partition continuity and opposing fades");
            previous = newItem.Share;
            if (i == 60) Expect(Math.Abs(newItem.Opacity - .5) < .001, "arrival visible at midpoint");
        }
        grid.Seek(.37, area);
        var halfway = grid.Cells.ToDictionary(x => x.Key, x => (x.Bounds, x.Opacity));
        grid.Set(c, area);
        grid.Seek(0, area);
        Expect(grid.Cells.Where(x => x.Share > 0).All(x => halfway[x.Key] == (x.Bounds, x.Opacity)),
            "interrupted motion starts exactly where the visible frame stopped");
        var resized = new Rect(0, 0, 235, 180);
        grid.Seek(.62, resized);
        Expect(Valid(resized), "resize during motion");
        grid.Seek(1, resized);
        grid.Prune();
        Expect(Valid(resized) && grid.Cells.Count() == c.Count && grid.Cells.All(x => x.Opacity == 1), "remove departed cells");

        var rng = new Random(8734);
        for (int i = 0; i < 80; i++)
        {
            var sizes = Enumerable.Range(0, 8).Select(_ => rng.Next(3) == 1 ? 0 : rng.Next(1, 26)).ToArray();
            sizes[i % 8] = 112;
            grid.Set(ReplayFrame(sizes), area);
            grid.Seek(rng.NextDouble(), area);
            Expect(Valid(area), "random top-set and order changes");
            if (i % 4 == 0) { grid.Seek(1, area); grid.Prune(); }
        }
        Console.WriteLine("Replay layout PASS 121 transition steps, rank changes, addition/removal, interruption, resize, 80 shuffled sets");
        CheckRenamedReplayFolder();
    }

    static void CheckRenamedReplayFolder()
    {
        Snapshot Sample(string name, long size, int day)
        {
            var at = new DateTimeOffset(2026, 10, day, 8, 0, 0, TimeSpan.Zero);
            var sample = new Snapshot(new ScanInfo { Volume = DemoData.Volume with { GuidPath = "test:history" }, Start = at, End = at, Sample = at });
            int folder = sample.AddFolder(0, name);
            sample.Folders[folder].Key = new(82);
            sample.Folders[folder].Created = 21;
            sample.Add(folder, "原稿.txt", new FileRow { Key = new(40), Created = 22, Logical = size, Size = size, Links = 1 });
            sample.Seal(default);
            return sample;
        }
        var a = Sample("初稿", 9_000_000, 1);
        var b = Sample("定稿", 12_000_000, 2);
        var canvas = new SpaceMap(_ => { }, new TileMenu(CaptureClipboard, CaptureExplorer));
        canvas.Show(a, new BrowserQuery().Run(a), null, false);
        var button = canvas.Children.OfType<Button>().Single();
        MenuCopy(button, a.Info.Volume.Root + "初稿");
        MenuExplore(button, ExplorerTarget.From(a, Node.Folder(1)));
        canvas.Show(b, new BrowserQuery().Run(b), Comparison.Compare(a, b), false);
        Expect(ReferenceEquals(button, canvas.Children.OfType<Button>().Single()) &&
            canvas.Cells.Single().Tile.Change == "+3 MB", "renamed folder retains tile and real delta");
        MenuCopy(button, b.Info.Volume.Root + "定稿");
        MenuExplore(button, ExplorerTarget.From(b, Node.Folder(1)));
        Console.WriteLine("Replay rename PASS identity, growth label and updated menu path");
    }

    // Capture the actual production control at deterministic instants. These
    // deliberately large synthetic changes make the animation easy to inspect.
    static void WriteReplayPreview()
    {
        const int width = 620, height = 217;
        var map = new SpaceMap(_ => { }) { Width = width, Height = height, Background = Brushes.White };
        var a = ReplayFrame(80, 55, 38, 28, 15);
        var b = ReplayFrame(36, 55, 85, 28, 26);
        var c = ReplayFrame(36, 55, 36, 28, 52, 47);
        map.AnimateTo(Guid.NewGuid(), a, false);
        void Arrange()
        {
            map.Measure(new Size(width, height));
            map.Arrange(new Rect(0, 0, width, height));
            map.UpdateLayout();
        }
        Arrange();
        var encoder = new GifBitmapEncoder();
        var palette = new BitmapPalette(Enumerable.Range(0, 8).SelectMany(k =>
        {
            var color = Ui.C(SpaceMap.ColorAt(k)).Color;
            return Enumerable.Range(0, 32).Select(i =>
            {
                byte Shade(byte x) => (byte)(x + Math.Round((255 - x) * i / 31d));
                return Color.FromRgb(Shade(color.R), Shade(color.G), Shade(color.B));
            });
        }).ToArray());
        foreach (var target in new[] { b, c, b, a })
        {
            map.AnimateTo(Guid.NewGuid(), target, true);
            for (int i = 0; i < 35; i++)
            {
                map.Paint(i / 35d);
                Arrange();
                var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(map);
                var indexed = new FormatConvertedBitmap(bmp, PixelFormats.Indexed8, palette, 0);
                encoder.Frames.Add(BitmapFrame.Create(indexed));
            }
            map.Paint(1);
        }
        using var encoded = new MemoryStream();
        encoder.Save(encoded);
        var gif = encoded.ToArray();
        int start = 13 + ((gif[10] & 128) == 0 ? 0 : 6 << (gif[10] & 7));
        using var file = File.Create(Path.Combine(Output, "playback.gif"));
        file.Write(gif.AsSpan(0, start));
        file.Write([0x21, 0xff, 0x0b]);
        file.Write("NETSCAPE2.0"u8);
        file.Write([3, 1, 0, 0, 0]);
        // WPF's GIF encoder emits untimed image descriptors. Delimit blocks
        // using their encoded lengths, then add the frame delay in 1/100 s.
        int n = 0;
        while (gif[start] != 0x3b)
        {
            if (gif[start] != 0x2c) throw new InvalidDataException("Missing GIF image descriptor");
            byte packed = gif[start + 9];
            int end = start + 11 + ((packed & 128) == 0 ? 0 : 6 << (packed & 7));
            while (gif[end] != 0) end += 1 + gif[end];
            byte delay = n++ % 35 == 0 ? (byte)95 : (byte)3;
            file.Write([0x21, 0xf9, 4, 4, delay, 0, 0, 0]);
            file.Write(gif.AsSpan(start, end + 1 - start));
            start = end + 1;
        }
        file.WriteByte(0x3b);
        Expect(n == 140, "animation frame count");
        Console.WriteLine($"render synthetic replay {width}x{height}, {encoder.Frames.Count} frames");
    }

    static async Task CheckPlayback()
    {
        var map = Id<SpaceMap>("Treemap");
        var size = map.RenderSize;
        var position = map.TranslatePoint(new Point(), shell.Surface);
        var savedButton = map.Children.OfType<Button>().First();
        var game = map.Children.OfType<Button>().Single(x => System.Windows.Automation.AutomationProperties.GetName(x).StartsWith("游戏"));
        MenuCopy(game, @"C:\Games");
        // Observe the whole transition, including frames delivered during the
        // button clicks and their layout passes, even on a busy dispatcher.
        var samples = new HashSet<double>();
        void Sample(object? sender, EventArgs args)
        {
            if (map.Progress is > 0 and < 1) samples.Add(map.Progress);
        }
        CompositionTarget.Rendering += Sample;
        await Click("Play");
        Expect(Text("这是回放起点") && Text("76 GB") && Text("暂停"), "replay first");
        Expect(ReferenceEquals(map, Id<SpaceMap>("Treemap")) && size == map.RenderSize &&
            position == map.TranslatePoint(new Point(), shell.Surface), "no layout shift at first frame");
        await Click("Play");
        await Click("Play");
        MenuCopy(game, @"C:\Games");
        await Idle();
        Expect(Text("播放") && !Text("暂停"), "right click pauses the pending frame");
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < MainWindow.ReplayInterval + TimeSpan.FromMilliseconds(120))
        {
            await Task.Delay(26);
            Layout(1200, 770);
        }
        CompositionTarget.Rendering -= Sample;
        Console.WriteLine($"Replay WPF motion enabled={SystemParameters.ClientAreaAnimation} intermediate samples={samples.Count}, final={map.Progress}");
        Expect(!SystemParameters.ClientAreaAnimation || samples.Count >= 4, "clock delivers multiple intermediate frames");
        Expect(Text("这是回放起点") && map.Progress == 1 && Text("播放"), "pause cancels already prepared next sample");
        Expect(map.Children.Contains(savedButton), "surviving folder button retained");
        Shot("replay11");
        await Click("下一份  →", true);
        Expect(Text("空闲空间增加 6 GB"), "C02 release");
        await Task.Delay(SpaceMap.Transition + TimeSpan.FromMilliseconds(100));
        Shot("replay17");
        Expect(map.Progress == 1 && map.RenderSize == size && position == map.TranslatePoint(new Point(), shell.Surface),
            "same preview position from baseline to compared frame");
        await Click("Play");
        await Task.Delay(MainWindow.ReplayInterval + TimeSpan.FromMilliseconds(130));
        await Idle();
        Expect(Text("空闲空间减少 14 GB") && Text("播放"), "C03 auto advance and end of playback");
        await Task.Delay(SpaceMap.Transition);
        Shot("replay18");
        Expect(ReferenceEquals(map, Id<SpaceMap>("Treemap")) && map.Children.Contains(savedButton), "automatic advance preserves map");
        await Click("HistoryResidual");
        Expect(Text("差额来源") && Text("仍无法定位") && Text("2,000,000,000 B"), "open current residual directly from history");
        await Click("CloseResidual");
        Expect(Text("待调查 22 GB"), "residual closes on same comparison");
        await Click("TabHistory");
        await Click("上一份  ←", true);
        await Click("下一份  →", true);
        Expect(Text("空闲空间减少 14 GB"), "interrupted manual navigation selects correct comparison");
        Console.WriteLine("Replay controls PASS stable layout, pause, resume, automatic advance, residual shortcut and rapid seeking");
    }
}
