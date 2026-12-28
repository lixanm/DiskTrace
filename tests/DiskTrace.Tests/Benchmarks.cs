using System.Diagnostics;
using System.Runtime.CompilerServices;
using DiskTrace.Core;

internal static partial class Program
{
    static void Bench(string work)
    {
        var v = Volumes.GetAll().First(x => x.Root == Path.GetPathRoot(work));
        var process = Process.GetCurrentProcess();
        Console.WriteLine($"OS={Environment.OSVersion}, CPU={Environment.ProcessorCount}, RAM={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20}MiB, CLR={Environment.Version}");
        foreach (int count in new[] { 100_000, 1_000_000 })
        foreach (int depth in new[] { 1, 9 })
        for (int i = 1; i <= 3; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var home = Path.Combine(work, $"{count}-{depth}-{i}");
            var store = new HistoryStore(home);
            Measure(store, v, count, depth, i);
            var deleted = store.Delete([], true);
            Expect(deleted.Failed == 0, "benchmark cleanup");
            process.Refresh();
            Console.WriteLine($"  cumulative process peak {process.PeakWorkingSet64 / 1048576d:0.0} MiB");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Measure(HistoryStore store, Volume v, int count, int depth, int repetition)
    {
        var t = DateTimeOffset.UtcNow;
        var first = Generate(store, v, count, depth, t, false);
        var second = Generate(store, v, count, depth, t.AddHours(1), true);
        GC.Collect();
        var sw = Stopwatch.StartNew();
        var a = store.Load(first.info);
        var b = store.Load(second.info);
        long read = sw.ElapsedMilliseconds;
        sw.Restart();
        var r = Comparison.Compare(a, b);
        long compare = sw.ElapsedMilliseconds;
        Expect(r.G == 4096L * (count / 100) && r.L == 0 && r.Comparable == count, "1% grow");
        sw.Restart();
        var nodes = new BrowserQuery().Run(b);
        var query = sw.Elapsed.TotalMilliseconds;
        Expect(nodes.Sum(n => n.Credited(b) ?? 0) == b.Info.Allocated, "treemap totals");
        sw.Restart();
        var map = SpaceView.Build(b, 0, nodes);
        double mapMs = sw.Elapsed.TotalMilliseconds;
        Expect(map.Folders.Count == b.Folders.Count - 1 && map.Levels[0].Total == b.Root.Allocated,
            "catalog covers every subfolder at scale");
        sw.Restart();
        var search = new BrowserQuery(Search: "clip-0001").Run(b);
        long searchMs = sw.ElapsedMilliseconds;
        Console.WriteLine($"SYNTHETIC entries={count} depth={depth} run={repetition} folders={a.Folders.Count} pathChars={a.FilePath(123).Length} build={first.build}/{second.build}ms sort={first.sort}/{second.sort}ms publish={first.write}/{second.write}ms twoReads={read}ms compare={compare}ms firstScreen={read + compare}ms root={query:0.0}ms catalog={map.Folders.Count} map={mapMs:0.0}ms search={searchMs}ms bytes={first.bytes}/{second.bytes}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (ScanInfo info, long build, long sort, long write, long bytes) Generate(HistoryStore store, Volume v,
        int count, int depth, DateTimeOffset t, bool updated)
    {
        var sw = Stopwatch.StartNew();
        var s = new Snapshot(new ScanInfo
        {
            Volume = v, Start = t, End = t, Sample = t, Trigger = "仿真", Scope = "synthetic:benchmark"
        });
        var rng = new Random(51423);
        var chain = new int[depth];
        long birth = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToFileTime();
        int folder = 0;
        for (int i = 0; i < count; i++)
        {
            if (i % 64 == 0)
            {
                if (i % 2048 == 0)
                    for (int j = 1; j < depth; j++)
                        chain[j] = s.AddFolder(chain[j - 1], $"workspace-样本-{i:D7}-{j}");
                folder = s.AddFolder(chain[^1], $"cache-{i / 64:D6}");
            }
            long size = (long)rng.Next(0, 20_000) * 4096 + (updated && i % 100 == 0 ? 4096 : 0);
            long created = birth + rng.NextInt64(300_000_000_000_000);
            long random = rng.NextInt64(0, 1L << 32);
            var id = new FileKey(((ulong)random << 24) | (uint)(i + 1));
            s.Add(folder, $"clip-{i:D7}-{random:X8}.cache", new FileRow
            {
                Key = id, Created = created, Written = created + rng.Next(1000, 500_000), Size = size, Logical = Math.Max(0, size - 17),
                Links = 1, Attributes = 32
            });
        }
        long build = sw.ElapsedMilliseconds;
        sw.Restart();
        s.Seal(default);
        long sort = sw.ElapsedMilliseconds;
        sw.Restart();
        var result = store.Publish(s);
        return (s.Info, build, sort, sw.ElapsedMilliseconds, result.State.Records.First().Bytes);
    }

    static void NativeBench(string work)
    {
        var v = Volumes.GetAll().First(x => x.Root == Path.GetPathRoot(work));
        var process = Process.GetCurrentProcess();
        string samples = Path.Combine(work, "controlled");
        string Sample(int i) => Path.Combine(samples, $"group-{i / 100:D3}", $"样本-{i:D7}.data");
        for (int i = 0; i < 10_000; i++)
        {
            if (i % 100 == 0) Directory.CreateDirectory(Path.GetDirectoryName(Sample(i))!);
            File.WriteAllBytes(Sample(i), new byte[128]);
        }
        ReadPasses(samples, 1);
        // Move our generated sample set under a deeper prefix. Reuse the very
        // same files so a second layout does not allocate 10,000 extra files.
        var deep = Path.Combine(work, "deep");
        var nested = Path.Combine(deep, string.Join('\\', Enumerable.Range(1, 8).Select(i => $"workspace-长路径样本-{i:D2}")));
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        Directory.Move(samples, nested);
        samples = nested;
        ReadPasses(deep, 9);

        void ReadPasses(string root, int depth)
        {
            var store = new HistoryStore(Path.Combine(work, $"native-benchmark-store-{depth}"));
            Snapshot? prior = null;
            for (int run = 1; run <= 3; run++)
            {
                if (run > 1)
                    for (int i = 0; i < 10_000; i += 100) File.WriteAllBytes(Sample(i), new byte[8192 * (depth + run)]);
                var sw = Stopwatch.StartNew();
                long first = -1;
                var scan = new VolumeScanner(store.Location, p => { if (first < 0) first = sw.ElapsedMilliseconds; });
                var s = scan.ScanCore(v, root, "测试");
                long read = sw.ElapsedMilliseconds;
                Expect(s.Count == 10_000 && s.Info.GapCount == 0, "all native files read");
                sw.Restart();
                var result = store.Publish(s);
                long publish = sw.ElapsedMilliseconds;
                sw.Restart();
                var current = store.Load(s.Info);
                var report = prior == null ? null : Comparison.Compare(prior, current);
                long load = sw.ElapsedMilliseconds;
                if (report != null) Expect(report.Groups.Sum(g => g.Changes.Count) == 100 && report.Unknown == 0, "changed exactly 1%");
                process.Refresh();
                Console.WriteLine($"NTFS depth={depth} run={run} entries={s.Count} folders={s.Folders.Count} pathChars={s.FilePath(0).Length} first={first}ms scan={read}ms publish={publish}ms reload+compare={load}ms bytes={result.State.Records[0].Bytes} gaps={s.Info.GapCount} peak={process.PeakWorkingSet64 / 1048576d:0.0}MiB");
                prior = current;
            }
            var cts = new CancellationTokenSource();
            var timer = Stopwatch.StartNew();
            long? requested = null;
            var canceled = new VolumeScanner(store.Location, p =>
            {
                if (p.Processed < 1 || requested != null) return;
                requested = timer.ElapsedMilliseconds;
                cts.Cancel();
            }, cts.Token);
            ExpectError<OperationCanceledException>(() => canceled.ScanCore(v, root, "测试"), "real cancel");
            Expect(store.List().Records.Count == 3, "cancel kept prior history");
            Expect(requested.HasValue, "cancellation was requested");
            Console.WriteLine($"NTFS cancellation stopped {timer.ElapsedMilliseconds - requested}ms after request; three prior records intact");
        }
    }
}
