using System.Globalization;
using System.Runtime.InteropServices;

namespace DiskTrace.Core;

public readonly record struct Space(long? Total, long? Free)
{
    // Only populated when Windows' used, available and reserved counters
    // balance in the very same call. Storage reserve is a subset of Reserved.
    public long? Reserved { get; init; }
    public long? Used => Total - Free;
    public bool Valid => Total is > 0 && Free is >= 0 && Free <= Total;
}

public sealed record DiskLayout(uint Number, long? DiskBytes, long ExtentBytes);

// Optional evidence. DTRACE02 records written before these counters were
// introduced retain null values and their original file comparison scope.
public sealed record ListingSample(int Count, long Bytes, string Members);

public sealed record ScanObservations(long? StartFree, long? ArchiveBytes,
    long? FileTableLength = null, ListingSample? BlockedFiles = null)
{
    public long? Drift(Space end) => end.Valid && StartFree is >= 0 && StartFree <= end.Total
        ? StartFree - end.Free : null;
}

public sealed record Volume(string Root, string Label, string FileSystem, string GuidPath, uint Serial,
    Space Space, string? Unsupported = null, DiskLayout? Layout = null)
{
    public string Key => $"{GuidPath.ToUpperInvariant()}|{Serial:X8}|{FileSystem}";
    public bool Supported => Unsupported is null;
    public string Drive => Root.TrimEnd('\\');
    public string Title => $"{(string.IsNullOrWhiteSpace(Label) ? "本地磁盘" : Label)} ({Drive})";
}

public sealed record ScanInfo
{
    public const string CurrentMetric = "NTFS:standard+compression:1";
    public const string CurrentScope = "volume:default-stream:no-reparse:1";
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Volume Volume { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public DateTimeOffset Sample { get; init; }
    public string Metric { get; init; } = CurrentMetric;
    public string Scope { get; init; } = CurrentScope;
    public string State { get; init; } = "ready";
    public string Trigger { get; init; } = "手动";
    public int FileCount { get; init; }
    public int EntryCount { get; init; }
    public int FolderCount { get; init; }
    public int GapCount { get; init; }
    public long Allocated { get; init; }
    public ScanObservations? Observations { get; init; }
    public bool Published => State is "ready" or "partial";
    public long? Unlisted => Volume.Space.Used - Allocated;
    public bool Demo => Volume.GuidPath == DemoData.DemoKey;
    public TimeSpan Duration => End - Start;
    public string Stamp => End.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string ShortStamp => End.ToLocalTime().ToString("MM-dd HH:mm");
    public override string ToString() => Stamp;

    public string? BlockReason(ScanInfo b)
    {
        if (!Published || !b.Published) return "只能比较已完成的记录";
        if (Volume.Key != b.Volume.Key) return "两份记录来自不同的卷";
        if (Metric != b.Metric || Scope != b.Scope) return "统计规则或范围不同，请重新建立基线";
        if (Id == b.Id || End >= b.End) return "起点必须早于终点";
        return null;
    }

    public long? FreeDecreaseTo(ScanInfo b)
    {
        var x = Volume.Space;
        var y = b.Volume.Space;
        return BlockReason(b) == null && x.Valid && y.Valid && x.Total == y.Total ? x.Free - y.Free : null;
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct FileKey(ulong Low, ulong High = 0) : IComparable<FileKey>
{
    public int CompareTo(FileKey other) => High == other.High ? Low.CompareTo(other.Low) : High.CompareTo(other.High);
    public override string ToString() => $"{High:X16}{Low:X16}";
}

[StructLayout(LayoutKind.Sequential)]
public struct FileRow
{
    public FileKey Key;
    public long Created, Written, Logical, Size;
    public int Parent, NameOffset;
    public uint Links, Attributes;
    public readonly long? Allocated => Size < 0 ? null : Size;
    public readonly long? Length => Logical < 0 ? null : Logical;
}

public sealed class Folder(int parent, string name)
{
    public int Parent { get; } = parent;
    public string Name { get; } = name;
    public FileKey Key;
    public long Created, Written;
    public int First = -1, Count;
    public List<int>? Children;
    public long Allocated, Logical;
    public int Objects, Missing, Gaps;
}

public sealed record Gap(string Path, bool Directory, string Reason, int Error = 0, bool Excluded = false)
{
    public string Detail => Error == 0 ? Reason : $"{Reason} · 系统错误 {Error}";
}

public readonly record struct ScanProgress(int Processed, int Skipped, string Location, string Step);
public sealed class ScanException(string message, Exception? inner = null) : Exception(message, inner);

public static class Format
{
    private static readonly string[] Units = ["KB", "MB", "GB", "TB", "PB", "EB"];
    private static readonly string[] BinaryUnits = ["KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
    public static string Occupancy(long? bytes, bool binary)
    {
        if (bytes == null) return "未知";
        decimal n = Math.Abs((decimal)bytes.Value);
        int divisor = binary ? 1024 : 1000;
        string unit = "B";
        foreach (var next in binary ? BinaryUnits : Units)
        {
            if (n < divisor) break;
            n /= divisor;
            unit = next;
        }
        return (bytes < 0 ? "−" : "") + n.ToString("#,0.###", CultureInfo.InvariantCulture) + " " + unit;
    }
    public static string Size(long? bytes, bool signed = false)
    {
        if (bytes is null) return "未知";
        decimal n = Math.Abs((decimal)bytes.Value);
        string sign = bytes < 0 ? "−" : signed && n > 0 ? "+" : "";
        string unit = "B";
        foreach (var u in Units)
        {
            if (n < 1000) break;
            n /= 1000;
            unit = u;
        }
        return sign + n.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
    }
    public static string Delta(long? bytes) => Size(bytes, true);
    public static string Bytes(long? value) => value.HasValue ? $"{value.Value:N0} B" : "无法读取";
    public static string GiB(long? bytes) => bytes.HasValue
        ? ((decimal)bytes.Value / (1L << 30)).ToString("N3", CultureInfo.InvariantCulture) + " GiB" : "未知";
    public static string GB(long? bytes) => bytes.HasValue
        ? ((decimal)bytes.Value / 1_000_000_000m).ToString("N3", CultureInfo.InvariantCulture) + " GB" : "未知";

    public static string Exact(long? bytes) => bytes.HasValue ? $"{GiB(bytes)}   ·   {GB(bytes)}   ·   {Bytes(bytes)}" : "未知";
    public static string Portion(long? bytes, long total) => total <= 0 || bytes == null ? "—" :
        bytes > 0 && (decimal)bytes / total < .00005m ? "<0.01%" :
        ((decimal)bytes / total).ToString("0.##%", CultureInfo.InvariantCulture);
    public static string FileTime(long value) => value > 0 && value <= DateTime.MaxValue.ToFileTimeUtc()
        ? DateTime.FromFileTimeUtc(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "未知";
    public static string Duration(TimeSpan d) => d.TotalHours >= 1 ? $"{(int)d.TotalHours} 小时 {d.Minutes} 分" :
        d.TotalMinutes >= 1 ? $"{d.Minutes} 分 {d.Seconds} 秒" : $"{Math.Max(.01, d.TotalSeconds):0.##} 秒";
    public static string PathOf(string parent, string name) => parent.Length == 0 ? name : parent + "\\" + name;
    public static string Parent(string path) => path.LastIndexOf('\\') is int i && i >= 0 ? path[..i] : "";
    public static string Leaf(string path) => path[(path.LastIndexOf('\\') + 1)..];
    public static bool Under(string path, string prefix) => prefix.Length == 0 || path.Equals(prefix, StringComparison.Ordinal)
        || (path.Length > prefix.Length && path[prefix.Length] == '\\' && path.StartsWith(prefix, StringComparison.Ordinal));
}
