using DiskTrace.Core;

internal static partial class Program
{
    static Snapshot TestSnapshot(int hour) => new(new ScanInfo
    {
        Volume = DemoData.Volume,
        Start = DateTimeOffset.UnixEpoch.AddHours(hour),
        End = DateTimeOffset.UnixEpoch.AddHours(hour),
        Sample = DateTimeOffset.UnixEpoch.AddHours(hour),
        Trigger = "测试"
    });

    static FileRow Row(ulong id, long allocation, uint links = 1) => new()
    {
        Key = new(id), Size = allocation, Logical = allocation, Created = 100, Links = links
    };

    static void Reliability()
    {
        var a = TestSnapshot(1);
        var b = TestSnapshot(2);
        a.Seal(default); b.Seal(default);
        var empty = Comparison.Compare(a, b);
        Expect(empty.Status == "ok" && empty.N == 0 && empty.U == 0, "complete empty scans");
        b.AddGap(0, new Gap("unread", true, "denied", 5));
        Expect(Comparison.Compare(a, b).N == null, "ambiguous empty scans");

        var partial = TestSnapshot(2);
        partial.Add(0, "one-link-only", Row(3, 7890, 2));
        partial.Seal(default);
        var incomplete = Comparison.Compare(a, partial);
        Expect(incomplete.Status == "noComparable" && incomplete.Unknown == 1, "missing aliases");
        var conflict = TestSnapshot(2);
        conflict.Add(0, "link-b", Row(4, 8192, 2));
        conflict.Add(0, "link-a", Row(4, 4096, 2));
        conflict.Seal(default);
        Expect(conflict.Root.Missing == 1 && conflict.Gaps.Count == 2 && conflict.Root.Allocated == 0, "conflicting aliases excluded");
        var retried = TestSnapshot(2);
        retried.Add(0, "link-b", Row(4, 8192, 2));
        retried.Add(0, "link-a", Row(4, 4096, 2));
        int retries = 0;
        retried.Seal(default, _ => { retries++; return Row(4, 8192, 2); });
        Expect(retries == 2 && retried.Root.Missing == 0 && retried.Root.Allocated == 8192 && retried.Alias(0), "alias retry");

        var left = TestSnapshot(1);
        var before = left.AddFolder(0, "before");
        left.Folders[before].Key = new(91);
        left.Folders[before].Created = 123;
        left.Add(before, "visible", Row(10, 1000));
        int child = left.AddFolder(before, "missing");
        left.Add(child, "nested", Row(11, 2000));
        int neighbor = left.AddFolder(before, "missing-sibling");
        left.Add(neighbor, "visible", Row(12, 3000));
        left.Seal(default);
        var right = TestSnapshot(2);
        var after = right.AddFolder(0, "AFTER");
        right.Folders[after].Key = new(91);
        right.Folders[after].Created = 123;
        right.Add(after, "visible", Row(10, 1000));
        // The skipped reparse point has no directory ID of its own.
        right.AddGap(after, new Gap(@"AFTER\missing", true, "unread"));
        right.Seal(default);
        var changed = Comparison.Compare(left, right);
        Expect(changed.Unknown == 1 && changed.G == 0 && changed.L == 3000, "map gap across renamed parent only");
        Expect(changed.Groups.SelectMany(g => g.Changes).Single(c => c.Delta == null).Old == left.FindFile(@"before\missing\nested"), "projected gap evidence");
        right.Info = right.Info with { End = DateTimeOffset.UnixEpoch };
        var restored = Comparison.Compare(right, left);
        Expect(restored.Unknown == 1 && restored.G == 3000 && restored.L == 0, "reverse projection");
        right.Folders[after].Created = 124;
        Expect(Comparison.Compare(right, left).Unknown == 0, "reused directory id does not project");

        var linkedA = TestSnapshot(1);
        var linkedB = TestSnapshot(2);
        linkedA.Add(0, "common", Row(100, 4096, 2));
        linkedA.Add(0, "other", Row(100, 4096, 2));
        linkedB.Add(0, "alias", Row(100, 12288, 2));
        linkedB.Add(0, "common", Row(100, 12288, 2));
        linkedA.Seal(default); linkedB.Seal(default);
        var linked = Comparison.Compare(linkedA, linkedB);
        var shared = linked.Groups.Single().Changes.Single();
        Expect(linked.Path(shared) == "common" && linkedA.FilePath(shared.Old) == "common" && linked.G == 8192, "shared path before canonical alias");
        Expect(shared.Kind == (EventKind.Grow | EventKind.Links) && linked.Known(new HashSet<FileKey> { new(100) }) == 8192, "one event and one mark per object");
        Expect(new BrowserQuery(Search: "OMMO").Run(linkedB).Single().Name(linkedB) == "common", "case-insensitive substring");
        Expect(new BrowserQuery().Run(linkedB).Sum(n => n.Credited(linkedB)) == linkedB.Info.Allocated, "occupancy sums once");

        var now = TestSnapshot(5);
        var cutoff = now.Info.End.ToFileTime() - TimeSpan.FromHours(168).Ticks;
        foreach (var (name, offset) in new[] { ("old", -1L), ("bound", 0L), ("end", TimeSpan.FromHours(168).Ticks), ("future", TimeSpan.FromHours(168).Ticks + 1) })
        {
            var row = Row((ulong)now.Count + 1, 4096);
            row.Written = cutoff + offset;
            now.Add(0, name, row);
        }
        now.Seal(default);
        Expect(new BrowserQuery(Recent: true).Run(now).Select(n => n.Name(now)).SequenceEqual(["bound", "end"]), "168 hour bounds");
        var hugeA = TestSnapshot(1);
        var hugeB = TestSnapshot(2);
        hugeA.Add(0, "large", Row(9, 9_100_000_000_000_000));
        hugeB.Add(0, "large", Row(9, 9_100_000_000_000_001));
        hugeA.Seal(default); hugeB.Seal(default);
        Expect(Comparison.Compare(hugeA, hugeB) is { N: 1, U: -1 }, "exact byte differences above floating point precision");
        const long gb = 1_000_000_000;
        var earlier = TestSnapshot(1);
        var later = TestSnapshot(2);
        earlier.Info = earlier.Info with { Volume = DemoData.Volume with { Space = new(500 * gb, 110 * gb) } };
        earlier.Add(0, "released", Row(4, 4 * gb));
        later.Add(0, "known", Row(1, 43 * gb, 2));
        later.Add(0, "known-link", Row(1, 43 * gb, 2));
        later.Add(0, "pending", Row(2, 7 * gb));
        earlier.Seal(default);
        later.Seal(default);
        var bill = Comparison.Compare(earlier, later);
        var marks = new HashSet<FileKey> { new(1), new(4) };
        Expect(bill.Known(marks) == 43 * gb && bill.Filter(ChangeFilter.Pending, marks).Sum(g => g.Gain) == 7 * gb, "I09 known positive objects, alias and negative excluded");
        Expect(bill.D == 48 * gb && bill.G == 50 * gb && bill.L == 4 * gb && bill.N == 46 * gb && bill.U == 2 * gb, "I09 preserved bill");
        marks.Clear();
        Expect(bill.Known(marks) == 0 && bill.Filter(ChangeFilter.Pending, marks).Sum(g => g.Gain) == 50 * gb && bill.U == 2 * gb, "I09 undo leaves bill intact");
        Console.WriteLine("I09 PASS 50 GB gain, 43 GB known, 7 GB pending, 46 GB net, 2 GB unexplained");
        Console.WriteLine("Boundaries PASS empty scans, hidden/unstable aliases, renamed gaps, exact 168h and byte precision");
    }
}
