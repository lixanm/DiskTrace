using DiskTrace.Core;

internal static partial class Program
{
    static void DirectoryCatalog()
    {
        var s = new Snapshot(new ScanInfo { Volume = DemoData.Volume });
        int a = s.AddFolder(0, "a");
        int second = s.AddFolder(0, "ab");
        int absent = s.AddFolder(a, "无法进入");
        s.AddGap(absent, new Gap(@"a\无法进入", true, "没有权限", 5));
        s.AddGap(a, new Gap(@"a\外部目录", true, "联接", 0, true));
        s.AddGap(a, new Gap(@"a\外部目录", true, "另一项原因"));
        s.AddGap(a, new Gap(@"a\不可读文件.dat", false, "没有权限", 5, true));
        int empty = s.AddFolder(a, "可见空目录");
        s.AddFolder(second, "可见空目录");
        int many = s.AddFolder(a, "批量");
        const int count = 20000;
        for (int i = 1; i <= count; i++)
        {
            int parent = s.AddFolder(many, $"组-{i:D5}");
            s.Add(parent, "相同名字.dat", new FileRow
            {
                Key = new((ulong)i), Size = i * 4096L, Logical = count - i + 1, Created = 12, Links = 1
            });
        }
        s.Seal(default);
        var nodes = new BrowserQuery(a).Run(s);
        var view = SpaceView.Build(s, a, nodes);
        Expect(view.Folders.Count == count + 4, "catalog covers 20k+ folders, including one skipped entry");
        var names = view.Folders.Select(n => n.Path(s)).ToHashSet();
        Expect(names.Count == view.Folders.Count && names.Contains(@"a\外部目录") && names.Contains(@"a\无法进入")
            && !names.Contains(@"ab\可见空目录") && !names.Contains(@"a\不可读文件.dat"), "dedup gaps, contain subtree, skip file gaps");
        Expect(view.Folders[0] == Node.Folder(many) && view.Folders[1].Name(s) == "组-20000", "descending allocation");
        Expect(view.Folders.Count(n => !n.Credited(s).HasValue) == 2 && Node.Folder(empty).Credited(s) == 0,
            "empty and unknown distinct");
        Expect(view.Levels[many].Largest.Count == 96 && view.Levels[many].Positive == count
            && view.Levels[many].Largest[0].Name(s) == "组-20000", "keep every row but cap nested map candidates");
        Expect(view.Levels[a].Total == 4096L * count * (count + 1) / 2, "no double counting of parent folders");
        var all = SpaceView.Build(s, 0, new BrowserQuery().Run(s));
        Expect(all.FilterFolders(s, "可见空目录", BrowserSort.Name, false).Count == 2, "same name across parents");
        Expect(all.FilterFolders(s, "C:/A/可见空目录", BrowserSort.Name, false).Single() == Node.Folder(empty),
            "case insensitive full folder path and separator");
        Expect(view.FilterFolders(s, "组-", BrowserSort.Logical, false)[0].Name(s) == "组-00001", "logical order");
        Expect(view.FilterFolders(s, "组-", BrowserSort.Name, true)[0].Name(s) == "组-20000", "reverse name order");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ExpectError<OperationCanceledException>(() => SpaceView.Build(s, a, nodes, cts.Token), "cancel creation");
        ExpectError<OperationCanceledException>(() => all.FilterFolders(s, "组", BrowserSort.Allocated, false, cts.Token), "cancel search");
        Console.WriteLine($"Folder catalog PASS {view.Folders.Count} rows, scoped paths, every folder, exact totals, gaps, sorting and cancellation");
    }
}
