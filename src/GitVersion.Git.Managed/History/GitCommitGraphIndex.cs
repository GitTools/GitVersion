using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace GitVersion.Git;

/// <summary>Optional traversal data from a single-file SHA-1 Git commit-graph.</summary>
/// <seealso href="https://git-scm.com/docs/commit-graph-format"/>
internal sealed class GitCommitGraphIndex(byte[] data, int fanout, int lookup, int commits)
{
    private const int HashSize = GitObjectId.Sha1Size;
    private const int CommitSize = HashSize + 16;
    private const uint SaturatedGeneration = 0x3fffffff;

    public static GitCommitGraphIndex? TryOpen(string commonDirectory)
    {
        try
        {
            var path = Path.Combine(commonDirectory, "objects", "info", "commit-graph");
            if (!File.Exists(path))
            {
                return null;
            }

            return Parse(File.ReadAllBytes(path));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const uint NoParent = 0x70000000;

    // Only immutable metadata is shared. Each walk owns its flags and child counts.
    internal sealed record Entry(uint Generation, long Time, ImmutableArray<GitObjectId> Parents);

    private readonly ConcurrentDictionary<GitObjectId, Entry> entries = new();
    private readonly Lazy<long> latestTime = new(() =>
    {
        long latest = 0;
        var count = ReadUInt32(data, fanout + 255 * 4);
        for (var i = 0; i < count; i++)
        {
            var offset = commits + i * CommitSize + HashSize + 8;
            latest = Math.Max(latest, ReadTime(data, offset));
        }

        return latest;
    });

    // A time-sorted single-tip walk inserts the tip first and never promotes equal times.
    public bool IsLatest(GitObjectId id) => TryGetEntry(id)?.Time == this.latestTime.Value;

    public Entry? TryGetEntry(GitObjectId id)
    {
        if (id.HashLength != HashSize)
        {
            return null;
        }

        if (this.entries.TryGetValue(id, out var cached))
        {
            return cached;
        }

        Span<byte> hash = stackalloc byte[HashSize];
        id.CopyTo(hash);
        var bucket = hash[0];
        var lower = bucket == 0 ? 0 : (int)ReadUInt32(data, fanout + (bucket - 1) * 4);
        var upper = (int)ReadUInt32(data, fanout + bucket * 4);

        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            var order = hash.SequenceCompareTo(data.AsSpan(lookup + middle * HashSize, HashSize));
            if (order == 0)
            {
                return ReadEntry(middle) is { } entry ? this.entries.GetOrAdd(id, entry) : null;
            }

            if (order < 0)
            {
                upper = middle;
            }
            else
            {
                lower = middle + 1;
            }
        }

        return null;
    }

    private Entry? ReadEntry(int position)
    {
        var offset = commits + position * CommitSize + HashSize;
        var first = ReadUInt32(data, offset);
        var second = ReadUInt32(data, offset + 4);
        var packed = ReadUInt32(data, offset + 8);
        var generation = packed >> 2;
        // An EDGE list for an octopus merge is not a direct parent position.
        // Fall back for these and for inconsistent or out-of-range references.
        if (generation is 0 or SaturatedGeneration || (first == NoParent && second != NoParent)
            || !ValidParent(first, generation) || !ValidParent(second, generation))
        {
            return null;
        }

        ImmutableArray<GitObjectId> parents = (first, second) switch
        {
            (NoParent, _) => [],
            (_, NoParent) => [ObjectId(first)],
            _ => [ObjectId(first), ObjectId(second)]
        };
        return new(generation, ReadTime(data, offset + 8), parents);
    }

    private static long ReadTime(byte[] data, int offset) =>
        (long)(BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, 8)) & 0x3ffffffffUL);

    private bool ValidParent(uint position, uint generation) =>
        position == NoParent || (position < ReadUInt32(data, fanout + 255 * 4)
            && (ReadUInt32(data, commits + (int)position * CommitSize + HashSize + 8) >> 2) < generation);

    private GitObjectId ObjectId(uint position) =>
        GitObjectId.Parse(data.AsSpan(lookup + (int)position * HashSize, HashSize));

    private static GitCommitGraphIndex? Parse(byte[] data)
    {
        const int headerSize = 8;
        const int entrySize = 12;
        var trailer = data.Length - HashSize;
        // Signature, format version, hash algorithm, and number of base graphs.
        if (trailer < headerSize + entrySize || !data.AsSpan(0, 6).SequenceEqual("CGPH\x01\x01"u8) || data[7] != 0)
        {
            return null;
        }

        var entryCount = data[6];
        var tableEnd = headerSize + (entryCount + 1) * entrySize;
        if (tableEnd > trailer || !HasValidChecksum(data, trailer))
        {
            return null;
        }

        var chunks = new Dictionary<uint, (int Start, int Length)>();
        var start = ReadOffset(data, headerSize);
        for (var index = 0; index < entryCount; index++)
        {
            var entry = headerSize + index * entrySize;
            var end = ReadOffset(data, entry + entrySize);
            var id = ReadUInt32(data, entry);
            if (start < tableEnd || end < start || end > trailer || id == 0
                || !chunks.TryAdd(id, ((int)start, (int)(end - start))))
            {
                return null;
            }

            start = end;
        }

        if (start != trailer || ReadUInt32(data, tableEnd - entrySize) != 0
            || !chunks.TryGetValue(0x4f494446, out var fanout) || fanout.Length != 256 * 4 // OIDF
            || !chunks.TryGetValue(0x4f49444c, out var lookup) // OIDL
            || !chunks.TryGetValue(0x43444154, out var commits)) // CDAT
        {
            return null;
        }

        var count = ReadUInt32(data, fanout.Start + 255 * 4);
        if (lookup.Length != (long)count * HashSize || commits.Length != (long)count * CommitSize)
        {
            return null;
        }

        return ValidFanout(data, fanout.Start, count) ? new(data, fanout.Start, lookup.Start, commits.Start) : null;
    }

    [SuppressMessage("Critical Security Hotspot", "S4790:Using weak hashing algorithms is security-sensitive",
        Justification = "Git commit-graph hash version 1 mandates SHA-1 for its file integrity checksum.")]
    private static bool HasValidChecksum(byte[] data, int trailer) =>
        SHA1.HashData(data.AsSpan(0, trailer)).AsSpan().SequenceEqual(data.AsSpan(trailer));

    private static bool ValidFanout(byte[] data, int start, uint count)
    {
        uint previous = 0;
        for (var bucket = 0; bucket < 256; bucket++)
        {
            var current = ReadUInt32(data, start + bucket * 4);
            if (current < previous || current > count)
            {
                return false;
            }

            previous = current;
        }

        return true;
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

    private static long ReadOffset(byte[] data, int entry) =>
        BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(entry + 4, 8));
}
