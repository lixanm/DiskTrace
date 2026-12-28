namespace DiskTrace.Core;

// Only bytes actually included in the two occupancy totals go in this bridge.
// An incomplete object's observed balance is not a file gain/loss estimate.
public sealed record ScopeEvidence(Change Item, long? AtStart, long? AtEnd)
{
    public long Balance => AtEnd.GetValueOrDefault() - AtStart.GetValueOrDefault();
}

public sealed record ArchiveClue(int Files, long Bytes);
public sealed record CoverageReason(string Reason, int Start, int End);

public sealed class ResidualAnalysis
{
    public long Scope { get; }
    public long Unlisted { get; }
    public long? Archives { get; }
    public long? Reserved { get; }
    public long Remaining { get; }
    public long? FileTableChange { get; }
    public long? BlockedListingChange { get; }
    public int CommonGaps { get; }
    public int OnlyAtStart => StartGaps.Count;
    public int OnlyAtEnd => EndGaps.Count;
    public IReadOnlyList<Gap> StartGaps { get; }
    public IReadOnlyList<Gap> EndGaps { get; }
    public IReadOnlyList<CoverageReason> Reasons { get; }
    public Change? LargestUnread { get; }
    public int WithoutReading { get; }
    public int SameLength { get; }
    public int ChangedScope { get; }
    public long ObservedAtStart { get; }
    public long ObservedAtEnd { get; }
    public IReadOnlyList<ScopeEvidence> Largest { get; }
    private readonly bool _archiveExcluded;
    private readonly ScanInfo _start, _end;

    internal ResidualAnalysis(Report report, CancellationToken ct)
    {
        var a = _start = report.A.Info;
        var b = _end = report.B.Info;
        // D − N = [(FB − FA) − N] + [(VB − FB) − (VA − FA)].
        Scope = b.Allocated - a.Allocated - report.N!.Value;
        Unlisted = b.Unlisted!.Value - a.Unlisted!.Value;
        Reserved = b.Volume.Space.Reserved - a.Volume.Space.Reserved;

        // Compare multisets, including the exact path, kind and error. Equal
        // counts alone do not imply that the same areas were skipped.
        var previous = new Dictionary<Gap, int>();
        var reasons = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);
        List<Gap> uniqueStart = [], uniqueEnd = [];
        foreach (var gap in report.A.Gaps)
        {
            ct.ThrowIfCancellationRequested();
            previous[gap] = previous.GetValueOrDefault(gap) + 1;
            var counts = reasons.GetValueOrDefault(gap.Reason);
            reasons[gap.Reason] = (counts.Start + 1, counts.End);
        }
        foreach (var gap in report.B.Gaps)
        {
            ct.ThrowIfCancellationRequested();
            var counts = reasons.GetValueOrDefault(gap.Reason);
            reasons[gap.Reason] = (counts.Start, counts.End + 1);
            if (!previous.TryGetValue(gap, out int count) || count == 0) { uniqueEnd.Add(gap); continue; }
            previous[gap] = count - 1;
            CommonGaps++;
            if (gap.Directory && gap.Excluded && gap.Reason == HistoryStore.ExclusionReason) _archiveExcluded = true;
        }
        foreach (var (gap, count) in previous)
            for (int n = 0; n < count; n++) uniqueStart.Add(gap);
        StartGaps = uniqueStart;
        EndGaps = uniqueEnd;
        Reasons = reasons.Select(p => new CoverageReason(p.Key, p.Value.Start, p.Value.End))
            .OrderByDescending(g => g.Start + g.End).ThenBy(g => g.Reason, StringComparer.Ordinal).ToArray();
        // Counters are observed before publishing each record. Never use
        // current history file sizes to fill in a missing historical sample.
        Archives = b.Observations?.ArchiveBytes - a.Observations?.ArchiveBytes;
        Remaining = Unlisted - Archives.GetValueOrDefault() - Reserved.GetValueOrDefault();
        FileTableChange = b.Observations?.FileTableLength - a.Observations?.FileTableLength;
        if (a.Observations?.BlockedFiles is { } prev && b.Observations?.BlockedFiles is { } next &&
            prev.Count == next.Count && prev.Count > 0 && prev.Members == next.Members)
            BlockedListingChange = next.Bytes - prev.Bytes;

        static long? Observed(Snapshot s, int i) =>
            i >= 0 && s.File(i).Key != default ? s.File(i).Allocated : null;

        var largest = new PriorityQueue<ScopeEvidence, long>();
        long longest = 0;
        if (report.Unknown != 0)
        {
            foreach (var group in report.Groups)
            {
                if (group.Unknown == 0) continue;
                foreach (var item in group.Changes)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.Delta.HasValue) continue;
                    var left = Observed(report.A, item.Old);
                    var right = Observed(report.B, item.New);
                    if (!left.HasValue && !right.HasValue)
                    {
                        WithoutReading++;
                        if (item.Old >= 0 && item.New >= 0)
                        {
                            ref readonly var first = ref report.A.File(item.Old);
                            ref readonly var last = ref report.B.File(item.New);
                            if (first.Created > 0 && first.Created == last.Created &&
                                first.Logical >= 0 && last.Logical >= 0)
                            {
                                if (first.Logical == last.Logical) SameLength++;
                                if (last.Logical > longest) { LargestUnread = item; longest = last.Logical; }
                            }
                        }
                        continue;
                    }
                    ObservedAtStart += left.GetValueOrDefault();
                    ObservedAtEnd += right.GetValueOrDefault();
                    var amount = right.GetValueOrDefault() - left.GetValueOrDefault();
                    if (amount == 0) continue;
                    ChangedScope++;
                    var magnitude = Math.Abs(amount);
                    if (largest.Count >= 3 && largest.TryPeek(out _, out var min) && magnitude <= min) continue;
                    largest.Enqueue(new(item, left, right), magnitude);
                    if (largest.Count > 3) largest.Dequeue();
                }
            }
        }
        Largest = largest.UnorderedItems.OrderByDescending(x => x.Priority).Select(x => x.Element).ToArray();
    }

    public ArchiveClue? RetainedArchives(IEnumerable<HistoryEntry> entries)
    {
        var start = _start;
        var end = _end;
        if (Archives.HasValue || !_archiveExcluded || start.Demo || start.Sample < DateTimeOffset.UnixEpoch ||
            end.Sample <= start.Sample) return null;
        int count = 0;
        long bytes = 0;
        // Legacy hint only: a surviving .dtr must have been created and
        // finished between these two space samples, on the relevant volume.
        foreach (var e in entries)
        {
            if (e.Archive is not { } file || file.Serial != start.Volume.Serial || e.Info.Volume.Key != start.Volume.Key ||
                e.Info.Sample < start.Sample || e.Info.Sample >= end.Sample || file.Created < e.Info.Sample.ToFileTime() ||
                file.Written < file.Created || file.Written > end.Sample.ToFileTime() ||
                file.Allocation < 0 || file.Allocation > long.MaxValue - bytes) continue;
            count++;
            bytes += file.Allocation;
        }
        return count == 0 ? null : new(count, bytes);
    }
}
