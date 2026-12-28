using DiskTrace.Core;

internal static partial class Program
{
    static void History(string work, Snapshot a, Snapshot b)
    {
        string home = Path.Combine(work, "store");
        string staging = Path.Combine(home, $"{Guid.NewGuid():N}.stage");
        var store = new HistoryStore(home);
        var v = a.Info.Volume;
        var start = a.Info;
        var last = b.Info;
        Expect(store.List().Records.Count == 0, "empty");
        Expect(!store.Settings().Plan(v.Key).Enabled, "off by default");
        store.Preflight(v);
        store.Publish(a);
        store.Publish(b);
        File.WriteAllBytes(staging, new byte[1024]);
        store = new HistoryStore(home);
        Expect(!File.Exists(staging), "recover staging");
        Expect(store.List().Records.Count == 2, "two committed");
        Expect(store.List().Records.All(e => e.Archive is { Allocation: > 0 } f && f.Allocation == e.Bytes &&
            f.Created > 0 && f.Written >= f.Created && f.Serial == v.Serial), "retained archive clue comes from actual NTFS handles");
        var a1 = store.Load(a.Info);
        var b1 = store.Load(b.Info);
        Expect(a1.Info == a.Info && b1.Info == b.Info, "headers");
        Expect(a1.Gaps.SequenceEqual(a.Gaps), "gap round trip");
        Expect(a1.Info.Observations == a.Info.Observations && a1.Info.Volume.Space.Reserved == a.Info.Volume.Space.Reserved,
            "optional evidence round trip");
        for (int i = 0; i < a1.Count; i++)
            Expect(a1.FilePath(i) == a.FilePath(i) && a1.Alias(i) == a.Alias(i) && a1.File(i).Key == a.File(i).Key, "files round trip");
        var r = Comparison.Compare(a1, b1);
        Expect(r.N == b.Info.Allocated - a.Info.Allocated && r.Unknown == 0, "reload compare");
        var mark = r.Groups.SelectMany(g => g.Changes).First(c => c.Delta > 0);
        var keys = new HashSet<FileKey> { r.Key(mark), new(333, 999) };
        store.Mark(r, keys);
        Expect(store.Known(r).SetEquals([r.Key(mark)]), "pair mark persisted");
        store.Mark(r, new HashSet<FileKey>());
        Expect(store.Known(r).Count == 0, "undo");
        store.Mark(r, keys);

        var plan = new DailyPlan(true);
        var t = b.Info.End;
        Expect(plan.Next(last) == t.AddHours(24), "daily next");
        Expect(!plan.Due(last, t.AddHours(23), false) && plan.Due(last, t.AddDays(2), false), "daily due");
        Expect(!plan.Due(last, t.AddDays(2), true) && !(plan with { Paused = true }).Due(last, t.AddDays(2), false), "busy/paused");
        plan = plan.Delay(t.AddHours(30));
        Expect(!plan.Due(last, t.AddHours(53), false) && plan.Due(last, t.AddHours(54), false), "backoff");
        var prefs = new Preferences { SelectedVolume = v.Key };
        prefs.Daily[v.Key] = plan;
        store.Save(prefs);
        Expect(store.Settings().Plan(v.Key) == plan, "settings reload");

        for (int k = 2; k < 7; k++)
        {
            b.Info = last with { Id = Guid.NewGuid(), End = t.AddHours(k) };
            store.Publish(b);
        }
        var before = store.List();
        Expect(before.Records.Count == 7 && before.Bytes > 0, "keep 7");
        b.Info = last with { Id = Guid.NewGuid(), End = t.AddHours(8) };
        ExpectError<OperationCanceledException>(() => store.Publish(b, new CancellationToken(true)), "cancel before publish");
        ExpectError<ScanException>(() => new HistoryStore(home, 1).Publish(b), "global budget");
        int calls = 0;
        ExpectError<ScanException>(() => new HistoryStore(home, available: () => calls++ == 0 ? long.MaxValue / 2 : 0).Publish(b), "write full");
        Expect(store.List().Records.Select(x => x.Info.Id).SequenceEqual(before.Records.Select(x => x.Info.Id)), "older history retained");
        Expect(store.List().LeftOver == 0, "staging cleaned");
        Expect(store.Known(r).Count == 1, "marks survived failed attempts");
        var result = store.Publish(b);
        Expect(result.Rotated == 1 && result.State.Records.Count == 7 && result.State.Records.All(x => x.Info.Id != start.Id), "8th rotates");
        Expect(!Directory.EnumerateFiles(home, "*.known").Any(), "rotated marks cleaned");
        Expect(store.Delete([Guid.NewGuid()]).Removed == 0, "external ids ignored");
        Expect(store.Delete([last.Id]).Removed == 1 && store.List().Records.Count == 6, "delete one");
        var newest = store.List().Records[0];
        using (var corrupt = File.OpenWrite(Path.Combine(home, newest.Info.Id.ToString("N") + ".dtr")))
        {
            corrupt.Position = corrupt.Length - 1;
            corrupt.WriteByte(0xFC);
            corrupt.SetLength(corrupt.Length - 2);
        }
        ExpectError<ScanException>(() => store.Load(newest.Info), "corrupt snapshot");
        File.WriteAllText(Path.Combine(home, "unrelated.dtr"), "test");
        var removed = store.Delete([], true);
        Expect(removed.Failed == 0 && store.List().Records.Count == 0 && store.List().Bytes == 0, "clear all");
        Expect(File.Exists(Path.Combine(home, "unrelated.dtr")), "unrelated file kept");
        b.Info = last;
        Console.WriteLine("History PASS save, reopen, checksum, cancel, quota, staging, 7+1 rotation, cleanup, daily, pair marks");
    }

    static void Candidates()
    {
        var scans = DemoData.Samples();
        var hs = scans.Select(x => x.Info).ToList();
        Expect(hs.Select(x => x.Volume.Space.Free).SequenceEqual(new long?[] { 76_000_000_000, 82_000_000_000, 62_000_000_000 }), "I07 playback");
        foreach (long gb in new long[] { 80, 79, 100 })
        {
            var result = HistorySearch.Find(hs, hs[^1], gb * 1_000_000_000);
            Expect(result.Matches[0].Info == hs[1], "I08 tie/closest");
            Expect(result.Minimum == 76_000_000_000 && result.Maximum == 82_000_000_000 && result.Outside == (gb == 100), "I08 range");
        }
        Expect(HistorySearch.Find(hs, hs[0], 1).Matches.Count == 0, "I08 no earlier");
        Expect(HistorySearch.Find(hs, hs[^1] with { Volume = hs[^1].Volume with { Space = new(999_000_000_000, 100) } }, 1).Matches.Count == 0, "I08 exclude resize");
        Expect(Format.Size(4096) == "4.1 KB" && Format.Size(1) == "1 B" && Format.Delta(-1000) == "−1 KB" && Format.Size(null) == "未知", "units");
        Console.WriteLine("I07/I08/I09 PASS sample frames, search target, tie-break and out-of-range");
    }
}
