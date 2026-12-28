using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiskTrace.Core;

// DTRACE02: magic, bounded JSON header and digest, payload digest, then one
// compressed, indexed snapshot. Headers are readable without loading file names.
internal static class SnapshotCodec
{
    static ReadOnlySpan<byte> Magic => "DTRACE02"u8;
    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    const int Digest = 32;

    public static ScanInfo Header(Stream input)
    {
        using var reader = new BinaryReader(input, Encoding.UTF8, true);
        if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("记录版本不受支持");
        int length = reader.ReadInt32();
        if (length is < 20 or > 65536) throw new InvalidDataException();
        var json = reader.ReadBytes(length);
        if (!SHA256.HashData(json).AsSpan().SequenceEqual(reader.ReadBytes(Digest))) throw new InvalidDataException("记录摘要损坏");
        var h = JsonSerializer.Deserialize<ScanInfo>(json, Json) ?? throw new InvalidDataException();
        if (!h.Published || h.Id == Guid.Empty || h.EntryCount is < 0 or > 100_000_000 ||
            h.FolderCount is < 1 or > 20_000_000 || h.GapCount is < 0 or > 20_000_000 ||
            h.End < h.Start || h.Volume == null || h.Volume.Root == null ||
            h.Volume.GuidPath == null || h.Volume.Root.Length != 3 || !char.IsAsciiLetter(h.Volume.Root[0]) ||
            !h.Volume.Root.EndsWith(@":\", StringComparison.Ordinal) ||
            input.Length - input.Position <= Digest) throw new InvalidDataException();
        return h;
    }

    public static void Write(Snapshot s, FileStream file, Action<long> check, CancellationToken ct)
    {
        using var writer = new BinaryWriter(file, Encoding.UTF8, true);
        writer.Write(Magic);
        var json = JsonSerializer.SerializeToUtf8Bytes(s.Info, Json);
        writer.Write(json.Length);
        writer.Write(json);
        writer.Write(SHA256.HashData(json));
        long digestOffset = file.Position;
        writer.Write(new byte[Digest]);
        using var hash = SHA256.Create();
        using var digest = new CryptoStream(file, hash, CryptoStreamMode.Write, true);
        long last = 0;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (file.Position - last > 2 * 1024 * 1024)
                check(last = file.Position);
        }

        using (var encoder = new BrotliStream(digest, CompressionLevel.Fastest, true))
        using (var buffer = new BufferedStream(encoder, 128 * 1024))
        using (var body = new BinaryWriter(buffer))
        {
            for (int i = 0; i < s.Folders.Count; i++)
            {
                if ((i & 1023) == 0) Check();
                var f = s.Folders[i];
                body.Write(f.Parent);
                WriteText(body, f.Name);
                body.Write(f.Key.Low);
                body.Write(f.Key.High);
                body.Write(f.Created);
                body.Write(f.Written);
                body.Write(f.First);
                body.Write(f.Count);
                int direct = f.Gaps;
                if (f.Children != null) foreach (var child in f.Children) direct -= s.Folders[child].Gaps;
                body.Write(direct);
            }
            for (int i = 0; i < s.Gaps.Count; i++)
            {
                if ((i & 1023) == 0) Check();
                var g = s.Gaps[i];
                WriteText(body, g.Path);
                body.Write(g.Directory);
                WriteText(body, g.Reason);
                body.Write(g.Error);
                body.Write(g.Excluded);
            }
            body.Write(s.Names.Pages.Count);
            body.Write(s.Names.Tail);
            for (int i = 0; i < s.Names.Pages.Count; i++)
            {
                Check();
                var page = s.Names.Pages[i];
                body.Write(MemoryMarshal.AsBytes(page.AsSpan(0, i < s.Names.Pages.Count - 1 ? page.Length : s.Names.Tail)));
            }
            for (int start = 0; start < s.Count; start += Snapshot.Block)
            {
                Check();
                int n = Math.Min(Snapshot.Block, s.Count - start);
                body.Write(MemoryMarshal.AsBytes(s.Pages[start / Snapshot.Block].AsSpan(0, n)));
                body.Write(MemoryMarshal.AsBytes(s.Order.AsSpan(start, n)));
            }
        }
        digest.FlushFinalBlock();
        check(file.Length);
        file.Position = digestOffset;
        file.Write(hash.Hash!);
        file.Flush(true);
    }

    private static void WriteText(BinaryWriter w, string value)
    {
        w.Write(value.Length);
        w.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    private static string ReadText(BinaryReader r)
    {
        int length = r.ReadInt32();
        if (length is < 0 or > 1_000_000) throw new InvalidDataException();
        return string.Create(length, r, (dst, input) => input.BaseStream.ReadExactly(MemoryMarshal.AsBytes(dst)));
    }

    private static void CheckDigest(Stream input, CancellationToken ct)
    {
        Span<byte> stored = stackalloc byte[Digest];
        input.ReadExactly(stored);
        long start = input.Position;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[256 * 1024];
        int got;
        while ((got = input.Read(chunk)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(chunk, 0, got);
        }
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(stored)) throw new InvalidDataException("记录校验未通过");
        input.Position = start;
    }

    public static void Verify(Stream input, ScanInfo expected, CancellationToken ct)
    {
        input.Position = 0;
        if (Header(input) != expected) throw new InvalidDataException("记录摘要不一致");
        CheckDigest(input, ct);
    }

    public static Snapshot Read(Stream input, ScanInfo info, CancellationToken ct)
    {
        Verify(input, info, ct);
        using var decoder = new BrotliStream(input, CompressionMode.Decompress, true);
        using var data = new BufferedStream(decoder, 128 * 1024);
        using var body = new BinaryReader(data);
        var s = new Snapshot(info);
        int counted = 0;
        for (int i = 0; i < info.FolderCount; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            int parent = body.ReadInt32();
            string name = ReadText(body);
            if (i == 0 ? parent != -1 || name != "" : parent < 0 || parent >= i || !Win.ValidName(name))
                throw new InvalidDataException();
            if (i != 0) s.AddFolder(parent, name);
            var f = s.Folders[i];
            f.Key = new(body.ReadUInt64(), body.ReadUInt64());
            f.Created = body.ReadInt64();
            f.Written = body.ReadInt64();
            f.First = body.ReadInt32();
            f.Count = body.ReadInt32();
            f.Gaps = body.ReadInt32();
            if (f.Count < 0 || f.Gaps < 0 || f.Count > 0 && (f.First < 0 || f.First + f.Count > info.EntryCount))
                throw new InvalidDataException();
            counted += f.Count;
        }
        if (counted != info.EntryCount) throw new InvalidDataException();
        for (int i = 0; i < info.GapCount; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            s.Gaps.Add(new Gap(ReadText(body), body.ReadBoolean(), ReadText(body), body.ReadInt32(), body.ReadBoolean()));
        }
        int pages = body.ReadInt32();
        s.Names.Tail = body.ReadInt32();
        if (pages is < 0 or > 32768 || s.Names.Tail is < 0 or > 65536) throw new InvalidDataException();
        for (int i = 0; i < pages; i++)
        {
            ct.ThrowIfCancellationRequested();
            var page = new char[65536];
            data.ReadExactly(MemoryMarshal.AsBytes(page.AsSpan(0, i < pages - 1 ? page.Length : s.Names.Tail)));
            s.Names.Pages.Add(page);
        }
        s.Count = info.EntryCount;
        var order = new int[s.Count];
        for (int start = 0; start < s.Count; start += Snapshot.Block)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(Snapshot.Block, s.Count - start);
            var page = new FileRow[Snapshot.Block];
            data.ReadExactly(MemoryMarshal.AsBytes(page.AsSpan(0, n)));
            data.ReadExactly(MemoryMarshal.AsBytes(order.AsSpan(start, n)));
            s.Pages.Add(page);
            for (int i = start; i < start + n; i++)
            {
                ref readonly var row = ref s.File(i);
                if (row.Parent < 0 || row.Parent >= s.Folders.Count || row.NameOffset < 0 ||
                    row.NameOffset >> 16 >= pages || row.Size < -1 || row.Logical < -1)
                    throw new InvalidDataException();
                var folder = s.Folders[row.Parent];
                if (i < folder.First || i >= folder.First + folder.Count || !Win.ValidName(s.NameSpan(i)))
                    throw new InvalidDataException();
            }
        }
        if (data.ReadByte() != -1) throw new InvalidDataException();
        s.LoadOrder(order, ct);
        return s;
    }
}
