using DiskTrace.Core;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class Program
{
    static void CheckCapacity()
    {
        var volumes = Volumes.GetAll().Where(v => v.Supported).ToList();
        Expect(volumes.Count != 0, "ready NTFS volume");
        foreach (var v in volumes)
        {
            var drive = new DriveInfo(v.Root);
            var space = v.Space;
            Console.WriteLine($"Volume {v.Drive} NTFS total={space.Total} used={space.Used} free={space.Free} used+free={space.Used + space.Free}");
            Console.WriteLine($"  Volume size {Format.Exact(space.Total)}. DriveInfo total={drive.TotalSize}, totalFree={drive.TotalFreeSpace}, available={drive.AvailableFreeSpace}");
            if (v.Layout != null)
                Console.WriteLine($"  Disk {v.Layout.Number} bytes={v.Layout.DiskBytes} ({Format.GiB(v.Layout.DiskBytes)}) extent={v.Layout.ExtentBytes}");
            else Console.WriteLine("  Extent information unavailable");
            Expect(space.Valid && space.Used + space.Free == space.Total, "consistent volume read");
            if (drive.AvailableFreeSpace == drive.TotalFreeSpace)
                Expect(space.Total == drive.TotalSize, "volume and Windows capacity agree");
            if (v.Layout is { } device)
            {
                Expect(device.ExtentBytes >= space.Total, "volume fits extent");
                Expect(device.DiskBytes == null || device.DiskBytes >= device.ExtentBytes, "extent fits disk");
            }
        }
    }

    static void CapacityRules()
    {
        // A 0.2 header has no Layout property. It must keep its original
        // filesystem values even when the same volume has since been resized.
        var previous = new ScanInfo { Volume = DemoData.Volume with { Space = new(1L << 40, 270_001_234_560) }, FolderCount = 1 };
        var json = JsonSerializer.SerializeToNode(previous, new JsonSerializerOptions { IgnoreReadOnlyProperties = true })!;
        json["Volume"]!.AsObject().Remove("Layout");
        json["Volume"]!["Space"]!.AsObject().Remove("Reserved");
        json.AsObject().Remove("Observations");
        byte[] legacy = JsonSerializer.SerializeToUtf8Bytes(json);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write("DTRACE02"u8);
            writer.Write(legacy.Length);
            writer.Write(legacy);
            writer.Write(SHA256.HashData(legacy));
            writer.Write(new byte[33]);
        }
        stream.Position = 0;
        var decoded = SnapshotCodec.Header(stream);
        Expect(decoded.Volume.Layout == null && decoded.Volume.Space == previous.Volume.Space, "previous header remains readable");
        Expect(decoded.Volume.Space.Reserved == null && decoded.Observations == null, "legacy counters stay absent");
        Expect(Format.GiB(1L << 40) == "1,024.000 GiB", "binary units");
        Expect(Format.GB(1_000_000_000_000) == "1,000.000 GB", "decimal units");
        Expect(Format.GiB(null) == "未知" && Format.GB(null) == "未知", "no substitution for missing bytes");
        Span<byte> extent = stackalloc byte[32];
        extent.Clear();
        Expect(!Win.SingleExtent(extent[..24], 10000, out _, out _, out _), "reject truncated extents");
        BinaryPrimitives.WriteUInt32LittleEndian(extent, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(extent[8..], 7);
        BinaryPrimitives.WriteInt64LittleEndian(extent[16..], 1024 * 1024);
        BinaryPrimitives.WriteInt64LittleEndian(extent[24..], 8_000_000_000_000L);
        Expect(Win.SingleExtent(extent, 7_999_999_000_000, out uint number, out long start, out long bytes)
            && number == 7 && start == 1024 * 1024 && bytes == 8_000_000_000_000, "full 64-bit extent");
        Expect(!Win.SingleExtent(extent, 9_000_000_000_000, out _, out _, out _), "inconsistent extent");
        BinaryPrimitives.WriteUInt32LittleEndian(extent, 2);
        Expect(!Win.SingleExtent(extent, 10000, out _, out _, out _), "do not attribute a spanned volume to one disk");
        Console.WriteLine("Capacity rules PASS binary / decimal, 0.2 header, unknown and multi-extent guards");
    }
}
