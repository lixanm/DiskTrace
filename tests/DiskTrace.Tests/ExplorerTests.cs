using System.Runtime.InteropServices;
using System.Text;
using DiskTrace.Core;

internal static partial class Program
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool SHGetPathFromIDListEx(nint pidl, StringBuilder path, uint size, uint flags);

    // Exercise the NTFS identity and Windows shell parsing layers, substituting
    // receivers only at the final two operations that would open a real window.
    static void ExplorerChecks(Volume volume, string work)
    {
        var directory = Path.Combine(work, "中文 路径, 归档 & 计划");
        var name = "文件, a_b & 计划 🌏.txt";
        var file = Path.Combine(directory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(file, "test");
        var sample = new VolumeScanner(Path.Combine(work, "history")).ScanCore(volume, directory, "测试");
        ExplorerTarget From(Node node)
        {
            var target = ExplorerTarget.From(sample, node);
            var path = Path.Combine(directory, target.Relative);
            return target with { Relative = Path.GetRelativePath(volume.Root, path) };
        }
        var folder = From(Node.Folder(0));
        var item = From(Node.File(sample.FindFile(name)));
        string? opened = null, selected = null;
        int count = 0;
        bool Open(string path) { count++; opened = path; return true; }
        bool Select(nint pidl)
        {
            count++;
            var text = new StringBuilder(32768);
            if (!SHGetPathFromIDListEx(pidl, text, (uint)text.Capacity, 0)) return false;
            selected = text.ToString();
            return true;
        }

        FileLocation.Reveal(folder, Open, Select);
        Expect(opened == directory && selected == null && count == 1, "explore the directory itself");
        FileLocation.Reveal(item, Open, Select);
        Expect(selected == file && opened == directory && count == 2, "select the exact full item PIDL");
        using (var root = Win.Root(volume.Root, false))
        {
            var drive = folder with { Relative = "", Key = Win.Id(root).Key, Created = Win.AttributesOf(root).Created };
            FileLocation.Reveal(drive, Open, Select);
            Expect(opened == volume.Root && count == 3, "aggregate can open verified drive root");
        }

        void Reject(ExplorerTarget target) =>
            ExpectError<ScanException>(() => FileLocation.Reveal(target, Open, Select), "invalid or stale target");
        Reject(item with { Info = item.Info with { Volume = DemoData.Volume } });
        Reject(item with { Key = default });
        Reject(item with { Relative = "..\\" + name });
        Reject(item with { Created = item.Created + 1 });
        Reject(item with { Info = item.Info with { Volume = volume with { Serial = volume.Serial ^ 1u } } });
        Reject(item with { Directory = true });
        Reject(folder with { Directory = false });
        File.Move(file, file + ".moved");
        Reject(item);
        File.WriteAllText(file, "replacement");
        Reject(item);
        Directory.Move(directory, directory + ".moved");
        Directory.CreateDirectory(directory);
        Reject(folder);
        Expect(count == 3, "no fallback activation on an unavailable object");
        Console.WriteLine("Explorer PASS NTFS folder, drive root, full Windows file PIDL, punctuation, moved and replaced items");
    }
}
