using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DiskTrace.Core;

// Directory enumeration can supply a cached allocation for an ordinary file
// whose handle is denied. Never use it for the file ledger. Only compare two
// sums when the entire set of identities and creation times also matches.
internal sealed class BlockedListings
{
    readonly SortedDictionary<FileKey, (int Index, long Bytes)> _rows = [];
    bool _overflow;

    internal void Reset()
    {
        _overflow = false;
        _rows.Clear();
    }

    internal void Note(int index, FileRow file, long allocation)
    {
        if (_overflow || file.Size >= 0 || file.Key == default || file.Created <= 0 || allocation < 0 ||
            Win.Exclusion(file.Attributes) != null || (file.Attributes & (Win.Compressed | Win.Sparse | Win.DirectoryFlag)) != 0)
            return;
        // This is optional evidence, bounded independently of the volume size.
        if (_rows.Count >= 65536) { _overflow = true; _rows.Clear(); return; }
        if (!_rows.TryAdd(file.Key, (index, allocation))) _rows[file.Key] = (-1, 0);
    }

    internal ListingSample? Finish(Snapshot snapshot, CancellationToken ct)
    {
        if (_overflow || _rows.Count == 0) return null;
        using var members = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> identity = stackalloc byte[24];
        long bytes = 0;
        int count = 0;
        foreach (var (key, row) in _rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Index < 0 || snapshot.File(row.Index).Size >= 0 || snapshot.PathsFor(key).Skip(1).Any()) continue;
            if (row.Bytes > long.MaxValue - bytes) return null;
            BinaryPrimitives.WriteUInt64LittleEndian(identity, key.Low);
            BinaryPrimitives.WriteUInt64LittleEndian(identity[8..], key.High);
            BinaryPrimitives.WriteInt64LittleEndian(identity[16..], snapshot.File(row.Index).Created);
            members.AppendData(identity);
            bytes += row.Bytes;
            count++;
        }
        return count == 0 ? null : new(count, bytes, Convert.ToHexString(members.GetHashAndReset()));
    }
}
