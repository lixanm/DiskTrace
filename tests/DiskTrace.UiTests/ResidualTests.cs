using DiskTrace;
using DiskTrace.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    static async Task ResidualWorkflow(string home)
    {
        var store = new HistoryStore(Path.Combine(home, "evidence-samples"));
        var volume = Volumes.GetAll().First(v => v.Supported);
        store.Save(new Preferences { SelectedVolume = volume.Key });
        const long mb = 1_000_000;
        Snapshot Sample(bool second)
        {
            var at = new DateTimeOffset(2026, 6, second ? 18 : 17, 9, 0, 0, TimeSpan.FromHours(8));
            long free = (second ? 925 : 1000) * mb;
            var sample = new Snapshot(new ScanInfo
            {
                Volume = volume with { Space = new Space(10_000 * mb, free) { Reserved = (second ? 15 : 18) * mb } },
                End = at, Sample = at, Start = at.AddMinutes(-2), Scope = "test:residual", Trigger = "合成样例",
                Observations = new ScanObservations(free + (second ? -7 : 8) * mb, (second ? 32 : 10) * mb,
                    125 * mb, new(1, 300 * mb, new string('A', 64)))
            });
            void Add(string name, ulong id, long amount, long logical)
            {
                sample.Add(0, name, new FileRow { Key = new(id), Size = amount, Logical = logical, Created = 10, Links = 1 });
            }
            Add("调试样本.bin", 1, (second ? 60 : 20) * mb, (second ? 60 : 20) * mb);
            Add("写入索引.db", 2, second ? 4 * mb : -1, 4 * mb);
            Add("受限样本.dat", 3, -1, 300 * mb);
            sample.AddGap(0, new("受限样本.dat", false, "没有读取权限", 5));
            sample.AddGap(0, new("盘迹数据", true, HistoryStore.ExclusionReason, 0, true));
            if (!second) sample.AddGap(0, new("写入索引.db", false, "对象繁忙，暂时无法读取", 32));
            sample.Seal(default);
            return sample;
        }
        var a = Sample(false);
        var b = Sample(true);
        store.Publish(a);
        store.Publish(b);
        shell = new MainWindow(store, writeClipboard: CaptureClipboard);
        Layout(1200, 770);
        await shell.InitializeAsync();
        await Idle();
        await Click("Residual");
        Expect(Text("差额来源") && Text("+35 MB") && Text("不可比文件的统计差") && Text("+4 MB") &&
            Text("盘迹历史文件") && Text("+22 MB") && Text("Windows 保留空间") &&
            Text("−3 MB") && Text("12,000,000 B"), "all sources and remaining signed amount");
        Expect(Text("写入索引.db") && Text("对象繁忙") && Text("NTFS 主文件表") && Text("受限文件的目录读数") &&
            Text("受限样本.dat") && Text("+8 MB") && Text("−7 MB"), "file, gap, listing and scan time evidence");
        Expect(Id<Button>("ChangedGaps").IsEnabled && Id<Button>("Reason:没有读取权限").IsEnabled, "targeted coverage actions");
        var panel = Id<Border>("ResidualPanel");
        var image = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        var sampleVisual = new DrawingVisual();
        using (var brush = sampleVisual.RenderOpen())
            brush.DrawRectangle(new VisualBrush(panel), null, new Rect(panel.RenderSize));
        image.Render(sampleVisual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(Path.Combine(Output, "residual-sample.png"))) png.Save(stream);

        string[] ReadFilter(FrameworkElement body)
        {
            body.Measure(new Size(650, double.PositiveInfinity));
            body.Arrange(new Rect(body.DesiredSize));
            body.UpdateLayout();
            return All(body).OfType<TextBlock>().Select(x => x.Text).ToArray();
        }
        var delta = ReadFilter(shell.CoverageBody(null, Comparison.Compare(a, b).Residual, a, b));
        Expect(delta.Any(x => x.EndsWith("写入索引.db")) && !delta.Any(x => x.EndsWith("受限样本.dat")),
            "show differing coverage only");
        var byReason = ReadFilter(shell.CoverageBody("没有读取权限", null, a, b));
        Expect(byReason.Count(x => x.EndsWith("受限样本.dat")) == 2 && !byReason.Any(x => x.EndsWith("写入索引.db")),
            "filter paths by exact reason");
        await Click("ResidualObjects");
        Expect(Text("不可比") && !Text("调试样本.bin"), "object drill-down");
        Console.WriteLine("Residual UI PASS both counter sources, estimated vs measured, signed remainder, gap reasons, filtered path lists");
    }
}
