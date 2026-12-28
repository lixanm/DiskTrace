using DiskTrace.Core;

internal static partial class Program
{
    static void CheckResiduals()
    {
        const int unit = 4096;
        var valid = Win.MeasureSpace(100, 29, 65, 6, 0, unit);
        Expect(valid.Used == 71 * unit && valid.Reserved == 6 * unit, "disjoint Windows reserve");
        Expect(Win.MeasureSpace(100, 29, 66, 6, 0, unit).Reserved == null, "overlapping counter rejected");
        Expect(Win.MeasureSpace(100, 29, 65, 6, 1, unit).Reserved == null, "pool not inferred");
        Expect(Win.MeasureSpace(100, 29, 71, 0, 0, unit).Reserved == 0, "observed zero reserved");
        Expect(!Win.MeasureSpace(ulong.MaxValue, 3, 0, 0, 0, unit).Valid &&
            !Win.MeasureSpace(1, 2, 0, 0, 0, unit).Valid && !Win.MeasureSpace(1, 1, 0, 0, 0, 0).Valid, "invalid volume data");

        var a = TestSnapshot(1);
        var b = TestSnapshot(2);
        var listings = new BlockedListings();
        ListingSample? ReadBlocked(int hour, bool reverse, bool reused, long allocation)
        {
            listings.Reset();
            var blocked = TestSnapshot(hour);
            void File(ulong id, long bytes, uint flags = 0)
            {
                var f = Row(id, -1);
                if (id == 2 && reused) f.Created++;
                f.Attributes = flags;
                int index = blocked.Add(0, "entry-" + blocked.Count, f);
                listings.Note(index, f, bytes);
            }
            if (reverse) { File(2, allocation); File(1, unit); }
            else { File(1, unit); File(2, allocation); }
            File(3, 6 * unit); File(3, 6 * unit);
            File(4, 8 * unit, Win.Sparse); File(5, 10 * unit, Win.Compressed);
            File(6, unit, 0x400); File(0, unit);
            blocked.Seal(default);
            var listing = listings.Finish(blocked, default);
            Expect(blocked.Info.Allocated == 0 && listing?.Count == 2 && listing.Bytes == unit + allocation,
                "listing hint excludes duplicate aliases, unknown ids, links, compressed and sparse rows without credit");
            return listing;
        }
        var l1 = ReadBlocked(1, false, false, unit);
        var l2 = ReadBlocked(2, true, false, 2 * unit);
        var l3 = ReadBlocked(2, false, true, 2 * unit);
        Expect(l1!.Members == l2!.Members && l1.Members != l3!.Members, "listing set sorted by identity, reuse rejected");
        a.Info = a.Info with { Volume = a.Info.Volume with { GuidPath = "other", Serial = 4, Space = valid },
            Observations = new(34 * unit, 8 * unit, 40 * unit, l1) };
        b.Info = b.Info with { Volume = a.Info.Volume with { Space = Win.MeasureSpace(100, 24, 72, 4, 0, unit) },
            Observations = new(23 * unit, 11 * unit, 42 * unit, l2) };
        var skipped = new Gap("LocalStore", true, HistoryStore.ExclusionReason, 0, true);
        foreach (var snap in new[] { a, b })
        {
            snap.AddGap(0, skipped);
            snap.AddGap(0, new("busy", false, "busy", 32));
            var file = Row(100, -1);
            file.Logical = 200 * unit;
            snap.Add(0, "busy", file);
        }
        a.Add(0, "kept", Row(1, 5 * unit));
        b.Add(0, "kept", Row(1, 9 * unit));
        a.Add(0, "lost", Row(2, 7 * unit, 2));
        a.Add(0, "copy-link", Row(2, 7 * unit, 2));
        b.AddGap(0, new("lost", false, "denied", 5));
        a.AddGap(0, new("visible", false, "unstable", 1006));
        a.Add(0, "visible", Row(3, -1));
        b.Add(0, "visible", Row(3, 10 * unit));
        a.Add(0, "unidentified", Row(0, 17 * unit));
        a.Seal(default);
        b.Seal(default);
        var r = Comparison.Compare(a, b);
        var detail = r.Residual!;
        Expect(r.D == 5 * unit && r.N == 4 * unit && r.U == unit && r.Unknown == 4, "original ledger preserved");
        Expect(detail.Scope == 3 * unit && detail.Unlisted == -2 * unit, "positive scope / negative unlisted");
        Expect(detail.Archives == 3 * unit && detail.Reserved == -2 * unit && detail.Remaining == -3 * unit,
            "signed archive, reserve and remaining");
        Expect(detail.Scope + detail.Archives + detail.Reserved + detail.Remaining == r.U, "full bridge balances");
        Expect(detail.ObservedAtStart == 7 * unit && detail.ObservedAtEnd == 10 * unit &&
            detail.ChangedScope == 2 && detail.WithoutReading == 2 && detail.SameLength == 1, "hardlink, missing key and unknown size");
        Expect(detail.CommonGaps == 2 && detail.OnlyAtStart == 1 && detail.OnlyAtEnd == 1, "same count but different gap identities");
        Expect(detail.StartGaps.Single().Path == "visible" && detail.EndGaps.Single().Path == "lost" &&
            detail.Reasons.Any(x => x.Reason == "denied" && x.Start == 0 && x.End == 1), "gap changes by cause");
        Expect(detail.BlockedListingChange == unit && detail.FileTableChange == 2 * unit, "clues kept separate");
        b.Info = b.Info with { Observations = b.Info.Observations! with { BlockedFiles = l3 } };
        Expect(Comparison.Compare(a, b).Residual!.BlockedListingChange == null, "do not compare different sets by count");
        Expect(detail.Largest.Count == 2 && detail.Largest[0].AtStart == null && detail.Largest[0].Balance == 10 * unit &&
            detail.Largest[0].Item.Reason!.Contains("unstable") && detail.Largest[1].Balance == -7 * unit, "drill down to the actual error");
        Expect(a.Info.Observations!.Drift(a.Info.Volume.Space) == 5 * unit && b.Info.Observations!.Drift(b.Info.Volume.Space) == -unit,
            "drift never added to bridge");

        HistoryEntry Archive(ScanInfo scan, long size, uint serial = 4) => new(scan, size,
            new(serial, scan.Sample.ToFileTime() + 1, scan.Sample.ToFileTime() + 10, size));
        var candidates = new[] { Archive(a.Info, 100), Archive(b.Info, 200), Archive(a.Info, 300, 5),
            Archive(a.Info with { Sample = a.Info.Sample.AddMinutes(-1) }, 400),
            Archive(a.Info with { Volume = DemoData.Volume }, 500), new HistoryEntry(a.Info, 600),
            new HistoryEntry(a.Info, 700, new(4, a.Info.Sample.ToFileTime(), b.Info.Sample.ToFileTime() + 1, 700)) };
        Expect(detail.RetainedArchives(candidates) == null, "never deduct retained clue twice");
        a.Info = a.Info with { Observations = null, Volume = a.Info.Volume with { Space = new(100 * unit, 29 * unit) } };
        var old = Comparison.Compare(a, b).Residual!;
        Expect(old.Archives == null && old.Reserved == null && old.Remaining == -2 * unit, "mixed-version evidence");
        Expect(old.RetainedArchives(candidates) == new ArchiveClue(1, 100), "legacy time, volume, retention and exclusion checks");
        b.Info = b.Info with { Volume = b.Info.Volume with { Space = new(100 * unit, 25 * unit) } };
        var balanced = Comparison.Compare(a, b);
        Expect(balanced.U == 0 && balanced.Residual is { Scope: > 0, Remaining: < 0 }, "offsetting amounts remain visible");
        b.Info = b.Info with { Volume = b.Info.Volume with { Space = new(100 * unit, 30 * unit) } };
        var negative = Comparison.Compare(a, b);
        Expect(negative.U == -5 * unit && negative.Residual!.Remaining == -8 * unit, "negative U sign");
        b.Info = b.Info with { Volume = b.Info.Volume with { Space = new(101 * unit, 30 * unit) } };
        Expect(Comparison.Compare(a, b).Residual == null, "no breakdown if resized");
        Console.WriteLine("Residual PASS exact signed reconciliation, scope evidence, optional samples and retained archive clues");
    }
}
