using System.Text.Json;

namespace DiskTrace.Core;

// Only used by the explicitly selected demonstration and by the regression suite.
public static class DemoData
{
    public const string DemoKey = "demo:disktrace";
    public static readonly Volume Volume = new(@"C:\", "示例磁盘", "NTFS", DemoKey, 0, new(500_000_000_000, 62_000_000_000));
    private static readonly Dictionary<string, string> Labels = new()
    {
        [@"Users\林舟\AppData\Local\光影剪辑\Cache"] = "剪辑缓存",
        [@"Users\林舟\Downloads"] = "下载",
        [@"Apps\星图\Logs"] = "应用日志",
        ["Temp"] = "临时文件",
        ["Games"] = "游戏",
        ["Projects"] = "项目文件",
        [@"Users\林舟\Pictures"] = "图片"
    };

    public static string Label(ScanInfo info, string path) => path.Length == 0 ? info.Volume.Drive + @"\" :
        info.Demo && Labels.TryGetValue(path, out var title) ? title : Format.Leaf(path);

    public static JsonDocument Fixture()
    {
        using var input = typeof(DemoData).Assembly.GetManifestResourceStream("cases.json")!;
        return JsonDocument.Parse(input);
    }

    public static List<Snapshot> Samples()
    {
        using var json = Fixture();
        var ids = new Dictionary<string, FileKey>();
        return json.RootElement.GetProperty("scans").EnumerateObject()
            .Select(item => Parse(json.RootElement, item.Value, ids, 0)).OrderBy(s => s.Info.End).ToList();
    }

    internal static Snapshot Parse(JsonElement root, JsonElement scan, Dictionary<string, FileKey> ids, int day)
    {
        if (scan.ValueKind == JsonValueKind.String) scan = root.GetProperty("scans").GetProperty(scan.GetString()!);
        JsonElement Field(string name) => scan.TryGetProperty(name, out var v) ? v : root.GetProperty("defaults").GetProperty(name);
        long? Number(JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : v.GetInt64();
        var end = scan.TryGetProperty("end", out var stamp) ? stamp.GetDateTimeOffset() : DateTimeOffset.UnixEpoch.AddDays(day);
        var snapshot = new Snapshot(new ScanInfo
        {
            Volume = Volume with
            {
                GuidPath = Field("volume").GetString() == "v1" ? DemoKey : Field("volume").GetString()!,
                Space = new(Number(Field("capacity")), Number(Field("free")))
            },
            Metric = Field("metric").GetString()!, State = Field("state").GetString()!,
            End = end, Sample = end, Start = end, Trigger = "示例"
        });
        var folders = new Dictionary<string, int> { [""] = 0 };
        int FolderOf(string path)
        {
            if (folders.TryGetValue(path, out int existing)) return existing;
            return folders[path] = snapshot.AddFolder(FolderOf(Format.Parent(path)), Format.Leaf(path));
        }
        var files = Field("files").EnumerateArray().ToList();
        var counts = files.CountBy(f => f[0].GetString()!).ToDictionary();
        foreach (var group in files.GroupBy(f => Format.Parent(f[1].GetString()!)))
        {
            int parent = FolderOf(group.Key);
            foreach (var f in group)
            {
                string id = f[0].GetString()!;
                if (!ids.TryGetValue(id, out var key)) ids.Add(id, key = new FileKey((ulong)ids.Count + 1));
                snapshot.Add(parent, Format.Leaf(f[1].GetString()!), new FileRow
                {
                    Key = key, Size = Number(f[2]) ?? -1, Logical = Number(f[2]) ?? -1,
                    Created = f[3].GetInt64(), Links = (uint)counts[id],
                    Written = f.GetArrayLength() > 4 ? f[4].GetDateTimeOffset().ToFileTime() : 0
                });
            }
        }
        foreach (var gap in Field("gaps").EnumerateArray())
            snapshot.AddGap(0, new Gap(gap.GetString()!, true, "没有读取权限", 5));
        snapshot.Seal(default);
        return snapshot;
    }
}
