using DiskTrace.Core;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Text;

internal static partial class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint attributes,
        uint disposition, uint flags, nint template);

    // The junction links a newly created child to the test's own root. No system
    // directory, drive mount or user data is involved in this loop test.
    static unsafe void TestJunction(string root)
    {
        string path = Path.Combine(root, "本地联接环");
        Directory.CreateDirectory(path);
        string target = @"\??\" + Path.GetFullPath(root);
        byte[] substitute = Encoding.Unicode.GetBytes(target);
        byte[] display = Encoding.Unicode.GetBytes(root);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0xA0000003u);
        writer.Write((ushort)(12 + substitute.Length + display.Length));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)substitute.Length);
        writer.Write((ushort)(substitute.Length + 2));
        writer.Write((ushort)display.Length);
        writer.Write(substitute); writer.Write((ushort)0);
        writer.Write(display); writer.Write((ushort)0);
        var data = stream.ToArray();
        using var h = CreateFileW(path, 0x40000000, 7, 0, 3, 0x02200000, 0);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        fixed (byte* input = data)
            if (!DeviceIoControl(h, 0x900A4, input, data.Length, 0, 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static void PermissionBoundary(string workspace, Volume v)
    {
        string root = Path.Combine(workspace, "permission-case");
        string own = Path.Combine(workspace, "permission-store");
        var dir = Directory.CreateDirectory(Path.Combine(root, "A"));
        Directory.CreateDirectory(Path.Combine(root, "AA"));
        File.WriteAllBytes(Path.Combine(root, "A", "f"), new byte[8064]);
        string other = Path.Combine(root, "AA", "f");
        File.WriteAllBytes(other, new byte[8064]);
        TestJunction(root);
        var a = new VolumeScanner(own).ScanCore(v, root, "测试");
        Expect(a.Count == 2 && a.Gaps.Any(g => g.Path == "本地联接环" && g.Excluded), "junction skipped");
        using var me = WindowsIdentity.GetCurrent();
        var original = dir.GetAccessControl(AccessControlSections.Access);
        try
        {
            var denied = dir.GetAccessControl(AccessControlSections.Access);
            denied.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
            dir.SetAccessControl(denied);
            using (var f = new FileStream(other, FileMode.Append, FileAccess.Write)) f.Write(new byte[5000]);
            var partial = new VolumeScanner(own).ScanCore(v, root, "测试");
            var diff = Comparison.Compare(a, partial);
            Expect(partial.Count == 1 && partial.Gaps.Any(g => g.Path == "A" && g.Error == 5), "denied folder logged");
            Expect(diff.Unknown == 1 && diff.G > 0 && diff.L == 0, "lost permission not disappearance");
            RestoreDirectoryAcl(dir, original);
            var recovered = new VolumeScanner(own).ScanCore(v, root, "测试");
            var newer = Comparison.Compare(partial, recovered);
            Expect(recovered.Count == 2 && newer.Unknown == 1 && newer.G == 0 && newer.L == 0, "permission restored not gain");
            Console.WriteLine($"NTFS junction PASS; ACL A denied+restored PASS; sibling AA growth={diff.G} loss={diff.L} excluded={diff.Unknown}");

            dir.MoveTo(Path.Combine(root, "改名后不可读"));
            RestoreDirectoryAcl(dir, denied);
            var hidden = new VolumeScanner(own).ScanCore(v, root, "测试");
            var afterRename = Comparison.Compare(recovered, hidden);
            Expect(hidden.Gaps.Any(g => g.Path == "改名后不可读" && g.Error == 5), "missing access after rename");
            Expect(afterRename.Unknown == 1 && afterRename.L == 0, "rename plus denied read is not a release");
            RestoreDirectoryAcl(dir, original);
            dir.MoveTo(Path.Combine(root, "A"));
            var restored = new VolumeScanner(own).ScanCore(v, root, "测试");
            var afterRestore = Comparison.Compare(hidden, restored);
            Expect(afterRestore.Unknown == 1 && afterRestore.G == 0, "access regained at a new name is not a gain");
            Console.WriteLine("NTFS renamed denied directory PASS, loss=0 and restored gain=0");

            var blocked = new FileInfo(other);
            using var restoreHandle = blocked.Create(FileMode.Open, FileSystemRights.Read | FileSystemRights.Write |
                FileSystemRights.ChangePermissions, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None, null);
            var previousFileAcl = restoreHandle.GetAccessControl();
            long actualBytes = restored.File(restored.FindFile(@"AA\f")).Size;
            try
            {
                // A listable directory can still expose FILE_READ_ATTRIBUTES.
                // Deny the synchronous probe on just this disposable sample.
                var descriptor = new RawSecurityDescriptor(previousFileAcl.GetSecurityDescriptorBinaryForm(), 0);
                descriptor.DiscretionaryAcl!.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied,
                    (int)(FileSystemRights.Synchronize | FileSystemRights.ReadAttributes), me.User!, false, null));
                var raw = new byte[descriptor.BinaryLength];
                descriptor.GetBinaryForm(raw, 0);
                var attributesDenied = new FileSecurity();
                attributesDenied.SetSecurityDescriptorBinaryForm(raw, AccessControlSections.Access);
                restoreHandle.SetAccessControl(attributesDenied);
                var limited = new VolumeScanner(own).ScanCore(v, root, "测试");
                var evidence = Comparison.Compare(restored, limited);
                Expect(limited.File(limited.FindFile(@"AA\f")).Allocated == null && evidence.N == 0,
                    "denied attributes leave file allocation unmeasured");
                Expect(limited.Info.Observations?.BlockedFiles is { Count: 1 } listing && listing.Bytes == actualBytes,
                    "enumerated allocation only recorded in separate hint");
                Expect(evidence.Residual?.Scope == -actualBytes && evidence.Residual.BlockedListingChange == null,
                    "scope tracks lost reading and no single-ended listing delta");
                var again = new VolumeScanner(own).ScanCore(v, root, "测试");
                Expect(Comparison.Compare(limited, again).Residual?.BlockedListingChange == 0,
                    "same blocked identity across two scans compares");
                Console.WriteLine("NTFS file attributes denied PASS, listing is a separate clue and contributes no file gain or loss");
            }
            finally
            {
                var clean = new FileSecurity();
                clean.SetSecurityDescriptorBinaryForm(previousFileAcl.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
                restoreHandle.SetAccessControl(clean);
            }
        }
        finally
        {
            RestoreDirectoryAcl(dir, original);
            Directory.Delete(Path.Combine(root, "本地联接环"));
        }
    }

    static void RestoreDirectoryAcl(DirectoryInfo dir, DirectorySecurity original)
    {
        var clean = new DirectorySecurity();
        clean.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
        dir.SetAccessControl(clean);
    }
}
