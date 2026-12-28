using System.Text.Json;
using DiskTrace.Core;

internal static partial class Program
{
    static void Fixtures()
    {
        using var data = DemoData.Fixture();
        var root = data.RootElement;
        int count = 0;
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            var names = new Dictionary<string, FileKey>();
            var a = DemoData.Parse(root, item.GetProperty("a"), names, 1);
            var b = DemoData.Parse(root, item.GetProperty("b"), names, 2);
            var report = Comparison.Compare(a, b);
            string test = item.GetProperty("id").GetString()!;
            var expected = item.GetProperty("expected");
            if (report.U != null)
            {
                var d = report.Residual!;
                Expect(report.U == d.Scope + d.Unlisted && d.Scope == d.ObservedAtEnd - d.ObservedAtStart,
                    test + " reconcile unlisted, scope and all unknown objects");
                Expect(d.Remaining == d.Unlisted && d.Archives == null && d.Reserved == null,
                    test + " do not fabricate unobserved archive/reserve amounts");
            }
            else Expect(report.Residual == null, test + " no amounts on absent U");
            Expect(report.Status == expected.GetProperty("status").GetString(), test + " status");
            foreach (var (name, value) in new[] { ("D", report.D), ("G", report.G), ("L", report.L), ("N", report.N), ("U", report.U) })
                Expect(value == expected.GetProperty(name).Deserialize<long?>(), test + " " + name);
            var changes = report.Groups.SelectMany(g => g.Changes).ToDictionary(c => names.Single(n => n.Value == report.Key(c)).Key);
            var events = expected.GetProperty("events");
            Expect(changes.Count == events.EnumerateObject().Count(), test + " events count");
            foreach (var e in events.EnumerateObject())
            {
                var flags = e.Value.GetString()!.Split('+').Aggregate(EventKind.None, (sum, part) => sum | Enum.Parse<EventKind>(part, true));
                Expect(changes[e.Name].Kind == flags, test + " " + e.Name);
            }
            if (report.N != null)
            {
                Expect(report.Groups.Sum(g => g.Gain) == report.G && report.Groups.Sum(g => g.Loss) == report.L, "group totals");
                Expect(report.Groups.Sum(g => g.Net ?? 0) == report.N, "net");
            }
            if (test == "C01")
            {
                Expect(a.Info.Allocated == 388_000_000_000 && b.Info.Allocated == 406_000_000_000, "fixture totals");
                Expect(report.Groups[0].Net == 12_000_000_000 && report.Groups[0].Changes.Count == 2, "cache");
                Expect(report.FolderContribution("Games") == 0, "game contribution");
                var marked = new HashSet<FileKey> { names["zip"] };
                Expect(report.G - report.Known(marked) == 15_000_000_000, "I09");
                Expect(report.Filter(ChangeFilter.Pending, marked).Sum(g => g.Gain) == 15_000_000_000, "pending");
                Expect(report.Filter(ChangeFilter.Known, marked).Sum(g => g.Gain) == 6_000_000_000, "known");
                Expect(report.Filter(ChangeFilter.Decrease, marked).Sum(g => g.Loss) == 3_000_000_000, "loss");
            }
            count++;
            Console.WriteLine($"{test} PASS {report.Status} D={report.D} G={report.G} L={report.L} N={report.N} U={report.U} events={changes.Count}");
        }
        Expect(count == 21, "fixture count");
        Console.WriteLine($"{count}/21 production comparison cases passed");
    }

    static void NativeDiff(Snapshot a, Snapshot b)
    {
        var report = Comparison.Compare(a, b);
        var events = report.Groups.SelectMany(g => g.Changes).ToList();
        Console.WriteLine($"Native diff G={report.G} L={report.L} N={report.N} unknown={report.Unknown}");
        foreach (var c in events) Console.WriteLine($"  {report.Path(c)} {c.Kind} {c.Delta}");
        void Check(string path, EventKind kind) => Expect(events.Any(c => report.Path(c) == path && c.Kind == kind), "event: " + path);
        Check(@"重命名\常规 🌏.dat", EventKind.Move);
        Check(@"小目录\追加.dat", EventKind.Grow);
        Check("alias1", EventKind.Links);
        Check("replace", EventKind.Appear);
        Check("replace", EventKind.Disappear);
        Check("copy", EventKind.Appear);
        Check("gone", EventKind.Disappear);
        Check("shrink", EventKind.Shrink);
        Check(@"小目录\movegrow", EventKind.Grow | EventKind.Move);
        Expect(events.Count == 9 && report.Unknown == 0, "only intended events");
        Expect(report.N == b.Root.Allocated - a.Root.Allocated, "net vs measured totals");
    }
}
