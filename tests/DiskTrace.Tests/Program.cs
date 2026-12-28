using DiskTrace.Core;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
    static int assertions;
    static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL " + message);
        assertions++;
    }
    static void ExpectError<T>(Action action, string message) where T : Exception
    {
        try { action(); } catch (T) { assertions++; return; }
        throw new Exception("Expected " + typeof(T).Name + " " + message);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--capacity")) { CheckCapacity(); return; }
        if (args.Contains("--capacity-json"))
        {
            var list = Volumes.GetAll().Where(v => v.Supported).Select(v => new
            {
                Drive = v.Root[..1], v.Space.Total, v.Space.Used, v.Space.Free, v.Layout
            }).ToArray();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(list));
            return;
        }
        var work = Path.GetFullPath("work");
        Directory.CreateDirectory(work);
        string root = Path.Combine(work, "isolated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            if (args.Contains("--benchmark")) { Bench(root); return; }
            if (args.Contains("--native-benchmark")) { NativeBench(root); return; }
            Fixtures();
            Candidates();
            Reliability();
            CheckResiduals();
            CapacityRules();
            DirectoryCatalog();
            if (!args.Contains("--fixtures")) Native(root);
            Console.WriteLine($"PASS {assertions} assertions");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(root)) == work && Path.GetFileName(root).StartsWith("isolated-"))
                Directory.Delete(root, true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string name, string target, nint unused);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern unsafe bool DeviceIoControl(SafeFileHandle file, uint code, void* input, int bytes, nint output, int length, out int returned, nint overlapped);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string path, out uint high);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Flags, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint Serial, High, Low, Links, FileHigh, FileLow;
    }

    static unsafe void Native(string work)
    {
        var v = Volumes.GetAll().First(x => x.Root == Path.GetPathRoot(work));
        Console.WriteLine($"{Environment.OSVersion}, x64={Environment.Is64BitProcess}, {v.FileSystem}, usable={v.Supported}, space={v.Space.Valid}");
        Expect(v.Supported, "test volume " + v.Unsupported);
        Expect(v.Space.Valid, "GetDiskSpaceInformationW");
        ExplorerChecks(v, work);
        string root = Path.Combine(work, "测试卷");
        string own = Path.Combine(root, "盘迹数据");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "excluded"), "excluded");
        string archive = Path.Combine(own, $"{Guid.NewGuid():N}.dtr");
        File.WriteAllBytes(archive, new byte[8500]);
        string path(string p) => Path.Combine(root, p);
        Directory.CreateDirectory(path("大目录"));
        Directory.CreateDirectory(path("小目录"));
        File.WriteAllBytes(path(@"大目录\常规 🌏.dat"), new byte[210_300]);
        File.WriteAllBytes(path(@"小目录\空文件"), []);
        File.WriteAllBytes(path(@"小目录\追加.dat"), new byte[4200]);
        File.WriteAllBytes(path("alias1"), new byte[4700]);
        File.WriteAllBytes(path("replace"), new byte[19003]);
        File.WriteAllBytes(path("shrink"), new byte[41377]);
        File.WriteAllBytes(path("movegrow"), new byte[1024]);
        File.WriteAllBytes(path("gone"), new byte[4000]);
        var deep = string.Join('\\', Enumerable.Repeat("超长目录测试", 45));
        Directory.CreateDirectory(path(deep));
        File.WriteAllBytes(path(deep + @"\测试.txt"), new byte[1234]);
        Expect(CreateHardLinkW(path("alias2"), path("alias1"), 0), "make hard link");
        using (var f = File.Create(path("sparse")))
        {
            Expect(DeviceIoControl(f.SafeFileHandle, 0x900C4, null, 0, 0, 0, out _, 0), "NTFS sparse");
            f.Position = 32_000_000; f.Write(new byte[4096]);
        }
        File.WriteAllBytes(path("compressed"), new byte[1_048_576]);
        using (var f = File.Open(path("compressed"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ushort format = 1;
            Expect(DeviceIoControl(f.SafeFileHandle, 0x9C040, &format, 2, 0, 0, out _, 0), "NTFS compression");
        }
        bool symlink = false;
        try { Directory.CreateSymbolicLink(path("loop"), root); symlink = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("SKIP symlink creation unavailable"); }

        var sw = Stopwatch.StartNew();
        var a = new VolumeScanner(own).ScanCore(v, root, "测试");
        Console.WriteLine($"Native A: {a.Count} paths / {a.Root.Objects} objects / {a.Folders.Count} directories / {a.Gaps.Count} gaps in {sw.ElapsedMilliseconds}ms");
        foreach (var gap in a.Gaps.Take(5)) Console.WriteLine($"  gap {gap.Detail}");
        Expect(a.FindFolder("盘迹数据") < 0, "storage excluded");
        Expect(a.Gaps.Any(g => g.Path == "盘迹数据" && g.Excluded), "storage gap");
        using (var archiveFile = File.OpenHandle(archive))
            Expect(a.Info.Observations?.ArchiveBytes == Win.SizeOf(archiveFile).Allocation, "only .dtr archived allocation sampled");
        Expect(a.Info.Observations?.Drift(a.Info.Volume.Space) != null, "observed initial and final free space");
        Console.WriteLine($"NTFS optional counters reserved={a.Info.Volume.Space.Reserved.HasValue}, MFT length={a.Info.Observations?.FileTableLength.HasValue}");
        if (symlink) Expect(a.Gaps.Any(g => g.Path == "loop" && g.Excluded), "loop skipped");
        Expect(a.FindFile(deep + @"\测试.txt") >= 0, "long path");
        Expect(a.Alias(a.FindFile("alias2")) && !a.Alias(a.FindFile("alias1")), "hard link primary");
        Expect(a.Count == a.Root.Objects + 1 && a.Root.Missing == 0, "dedup & coverage");
        foreach (var name in new[] { @"大目录\常规 🌏.dat", @"小目录\空文件", "sparse", "compressed", "alias1" })
        {
            int index = a.FindFile(name);
            Expect(index >= 0, "native file " + name);
            var row = a.File(index);
            long observed = GetCompressedFileSizeW(path(name), out uint high) + ((long)high << 32);
            using var handle = File.OpenHandle(path(name));
            Expect(GetFileInformationByHandle(handle, out var fileInfo), "by handle");
            long reference = name is "compressed" or "sparse" ? observed : Win.SizeOf(handle).Allocation;
            Console.WriteLine($"  {name} logical={row.Logical} allocated={row.Size} reference={reference} links={row.Links}");
            Expect(row.Key.Low == (fileInfo.FileLow + ((ulong)fileInfo.FileHigh << 32)) && row.Links == fileInfo.Links, "id/link");
            Expect(row.Size == reference, "physical size");
            if (name == "compressed") Expect((row.Attributes & Win.Compressed) != 0, "compression attribute");
            if (name == "sparse") Expect((row.Attributes & Win.Sparse) != 0 && row.Size < row.Logical, "sparse storage");
            Expect(row.Logical == new FileInfo(path(name)).Length, "logical size");
        }

        using var anchor = Win.Root(root);
        ulong serial = Win.Id(anchor).Volume;
        var original = a.File(a.FindFile("replace"));
        FileLocation.Check(root, "replace", false, original.Key, original.Created, serial);
        Directory.Move(path("大目录"), path("重命名"));
        using (var f = new FileStream(path(@"小目录\追加.dat"), FileMode.Append)) f.Write(new byte[8401]);
        Expect(CreateHardLinkW(path(@"小目录\新别名"), path("alias1"), 0), "add alias");
        File.Move(path("replace"), Path.Combine(work, "outside"));
        File.WriteAllBytes(path("replace"), new byte[5312]);
        File.Delete(path("gone"));
        using (var f = File.OpenWrite(path("shrink"))) f.SetLength(4000);
        File.Copy(path("shrink"), path("copy"));
        File.Move(path("movegrow"), path(@"小目录\movegrow"));
        using (var f = new FileStream(path(@"小目录\movegrow"), FileMode.Append)) f.Write(new byte[8000]);
        ExpectError<ScanException>(() => FileLocation.Check(root, "replace", false, original.Key, original.Created, serial), "path reused");
        ExpectError<Win32Exception>(() => FileLocation.Check(root, "gone", false, original.Key, original.Created, serial), "gone");
        using (var grow = File.OpenWrite(archive)) grow.SetLength(35000);
        var b = new VolumeScanner(own).ScanCore(v, root, "测试");
        var analysis = Comparison.Compare(a, b).Residual!;
        Expect(analysis.Archives > 0 && analysis.Archives == b.Info.Observations!.ArchiveBytes - a.Info.Observations!.ArchiveBytes,
            "archive growth excluded from file ledger and independently traced");
        Expect(CreateHardLinkW(Path.Combine(own, "more-links"), archive, 0), "archive hardlink");
        using (var ownDir = Win.Root(own))
            Expect(HistoryStore.ArchiveBytes(own, Win.Id(ownDir).Key, serial, default) == null,
                "ambiguous archives never counted twice");
        Expect(b.FindFile(@"重命名\常规 🌏.dat") >= 0, "renamed");
        Expect(b.File(b.FindFile(@"小目录\追加.dat")).Size > a.File(a.FindFile(@"小目录\追加.dat")).Size, "append");
        ExpectError<ScanException>(() => new VolumeScanner(own).ScanCore(v, path("missing"), "测试"), "root failure");
        ExpectError<ScanException>(() => new VolumeScanner(own).ScanCore(v with { Serial = 42 }, root, "测试"), "wrong volume");
        var canceled = new CancellationTokenSource();
        ExpectError<OperationCanceledException>(() => new VolumeScanner(own, _ => canceled.Cancel(), canceled.Token).ScanCore(v, root, "测试"), "cancel");
        NativeDiff(a, b);
        History(work, a, b);
        PermissionBoundary(work, v);
        if (symlink) Directory.Delete(path("loop"));
    }
}
