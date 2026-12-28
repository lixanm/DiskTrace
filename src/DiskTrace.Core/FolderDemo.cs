namespace DiskTrace.Core;

// A separate, clearly simulated drive for trying the nested map without
// scanning a personal volume. The three historical product cases stay intact.
public static class FolderDemo
{
    public static List<Snapshot> Create()
    {
        var volume = DemoData.Volume with { Label = "目录示例", Root = @"D:\", Serial = 1 };
        var at = new DateTimeOffset(2026, 6, 18, 9, 0, 0, TimeSpan.FromHours(8));
        var s = new Snapshot(new ScanInfo
        {
            Volume = volume, Start = at, End = at, Sample = at, Trigger = "示例",
            Scope = "demo:folders"
        });
        var names = new Dictionary<string, int> { [""] = 0 };
        int Folder(string path)
        {
            if (names.TryGetValue(path, out var i)) return i;
            int parent = Folder(Format.Parent(path));
            int id = s.AddFolder(parent, Format.Leaf(path));
            s.Folders[id].Written = at.AddDays(-1).ToFileTime();
            names.Add(path, id);
            return id;
        }
        void Fill(string path, params (string name, int mb)[] files)
        {
            int parent = Folder(path);
            foreach (var (name, mb) in files)
            {
                long size = mb * 1_000_000L;
                s.Add(parent, name, new FileRow
                {
                    Key = new((ulong)(s.Count + 1)), Created = at.AddDays(-60).ToFileTime(),
                    Written = at.AddDays(-(s.Count % 14)).ToFileTime(), Logical = size, Size = size, Links = 1
                });
            }
        }
        Fill(@"创作素材\视频\外景", ("湖光.mov", 53000), ("山脊.mov", 28600), ("日出.mov", 16400));
        Fill(@"创作素材\视频\航拍", ("原片 01.mov", 30000), ("原片 02.mov", 23000));
        Fill(@"创作素材\照片\旅行", ("2025.zip", 31000), ("2026.zip", 22500));
        Fill(@"创作素材\照片\原片", ("人像.zip", 19500), ("静物.zip", 11400));
        Fill(@"创作素材\音频", ("录音包.zip", 15300), ("环境音.wav", 4700));
        Fill(@"项目工作区\城市漫游\Library", ("索引.dat", 39900), ("贴图缓存.bin", 23200));
        Fill(@"项目工作区\城市漫游\Assets", ("模型.pack", 24300), ("地形.pack", 9300));
        Fill(@"项目工作区\交付文件", ("春季发布.zip", 32600), ("预览包.zip", 15400));
        Fill(@"项目工作区\素材备份", ("上周归档.zip", 17900));
        Fill(@"项目工作区\空文件夹");
        Fill(@"游戏库\星海旅途", ("场景.pak", 31500), ("资源.pak", 30100), ("音效.pak", 14600));
        Fill(@"游戏库\荒原之夏", ("地图.pak", 23700), ("资料片.pak", 15500));
        Fill(@"应用程序\剪辑工具", ("程序资源.dat", 22400), ("转场素材.dat", 13900));
        Fill(@"应用程序\建模工具", ("材质.dat", 21800), ("内置资源.dat", 14200));
        Fill(@"下载\系统镜像", ("测试环境.iso", 20400), ("安装盘.iso", 12600));
        Fill(@"下载\安装包", ("软件合集.zip", 17200), ("更新包.zip", 4200));
        Fill(@"缓存\渲染", ("代理文件.dat", 19200), ("帧缓存.bin", 9200));
        Fill(@"缓存\浏览器", ("本地缓存.dat", 5100));
        Fill(@"文档\归档", ("往期工程.zip", 12900), ("文档.zip", 5700));
        Fill(@"工具", ("工具箱.zip", 6400));
        Fill(@"临时文件", ("输出.tmp", 800));
        s.AddGap(0, new Gap("系统保留目录", true, "没有读取权限", 5));
        s.Seal(default);
        const long total = 1_000_000_000_000;
        var measured = volume with { Space = new(total, total - s.Info.Allocated - 12_000_000_000) };
        s.Info = s.Info with { Volume = measured };
        return [s];
    }
}
