using System.IO;
using System.Security.Cryptography;

namespace MetaApp.Core;

/// <summary>
/// Cuts a file into pieces, so an update downloads only those that the app on this PC doesn't have yet.
/// Where a cut is made depends only on the bytes just before it. When something is added in the middle, all later pieces therefore stay the same.
/// </summary>
/// <remarks>Both versions have to be cut in the same way. Raise the number in <see cref="Magic"/> after a change here; older apps then download the whole file.</remarks>
public static class Pieces
{
    private const int Least = 4096, Most = 65536, HashLength = 16;
    /// <summary>A cut about every 16 KB after the smallest size.</summary>
    private const ulong Mask = 0xFFFC_0000_0000_0000;
    private static readonly byte[] Magic = "MAP1"u8.ToArray();
    private static readonly ulong[] Gear = MakeGear();

    public readonly record struct Piece(long Start, int Length, UInt128 Hash);

    /// <summary>A part of the new file that has to be downloaded.</summary>
    public readonly record struct Missing(long Start, long Length);

    /// <param name="Known">Pieces of the new file and where the old file has them.</param>
    public sealed record Difference(long Size, IReadOnlyList<(Piece Piece, long From)> Known, IReadOnlyList<Missing> Missing)
    {
        public long Download { get; } = Missing.Sum(m => m.Length);
    }

    private static ulong[] MakeGear()
    {
        var gear = new ulong[256];
        ulong seed = 0x4D657461417070; // Always the same numbers.
        for (var i = 0; i < gear.Length; i++)
        {
            var x = seed += 0x9E3779B97F4A7C15;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
            gear[i] = x ^ (x >> 31);
        }
        return gear;
    }

    public static List<Piece> Split(Stream file)
    {
        var pieces = new List<Piece>();
        var buffer = new byte[1 << 22];
        long start = 0;
        int begin = 0, end = 0;
        var last = false;
        while (true)
        {
            if (!last && end - begin < Most)
            {
                Buffer.BlockCopy(buffer, begin, buffer, 0, end - begin);
                (begin, end) = (0, end - begin);
                var read = file.ReadAtLeast(buffer.AsSpan(end), buffer.Length - end, throwOnEndOfStream: false);
                last = read < buffer.Length - end;
                end += read;
            }
            if (begin == end) return pieces;
            var bytes = buffer.AsSpan(begin, Math.Min(Most, end - begin));
            var length = Cut(bytes);
            pieces.Add(new(start, length, Hash(bytes[..length])));
            begin += length;
            start += length;
        }
    }

    private static int Cut(ReadOnlySpan<byte> bytes)
    {
        ulong hash = 0;
        // Only the last 64 bytes count, so most of the smallest size can be skipped.
        for (var i = Least - 64; i < bytes.Length; i++)
        {
            hash = (hash << 1) + Gear[bytes[i]];
            if (i >= Least && (hash & Mask) == 0) return i + 1;
        }
        return bytes.Length;
    }

    private static UInt128 Hash(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, hash);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(hash);
    }

    // ---- The list of a new version, published beside its exe

    public static void SaveList(string file, string list)
    {
        using var source = File.OpenRead(file);
        var pieces = Split(source);
        using var writer = new BinaryWriter(File.Create(list));
        writer.Write(Magic);
        writer.Write(source.Length);
        writer.Write(pieces.Count);
        Span<byte> hash = stackalloc byte[HashLength];
        foreach (var piece in pieces)
        {
            writer.Write(piece.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt128LittleEndian(hash, piece.Hash);
            writer.Write(hash);
        }
    }

    /// <exception cref="InvalidDataException">The list is damaged or from another kind of version.</exception>
    public static List<Piece> ReadList(byte[] list, long size)
    {
        const int head = 16, line = 4 + HashLength;
        if (list.Length < head || !list.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("Not a list of pieces.");
        var count = BitConverter.ToInt32(list, 12);
        if (BitConverter.ToInt64(list, 4) != size || count < 0 || list.Length != head + (long)count * line) throw new InvalidDataException("The list of pieces doesn't match.");
        var pieces = new List<Piece>(count);
        long start = 0;
        for (var at = head; at < list.Length; at += line)
        {
            var length = BitConverter.ToInt32(list, at);
            if (length is < 1 or > Most) throw new InvalidDataException("A piece has a wrong size.");
            pieces.Add(new(start, length, System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(list.AsSpan(at + 4, HashLength))));
            start += length;
        }
        return start == size ? pieces : throw new InvalidDataException("The list of pieces isn't complete.");
    }

    /// <param name="gap">Missing parts closer together than this are downloaded in one go, because a request takes longer than a few more bytes.</param>
    public static Difference Compare(IReadOnlyList<Piece> old, IReadOnlyList<Piece> wanted, int gap = 1 << 15)
    {
        var places = new Dictionary<(UInt128, int), long>(old.Count);
        foreach (var piece in old) places.TryAdd((piece.Hash, piece.Length), piece.Start);
        var known = new List<(Piece, long)>(wanted.Count);
        var missing = new List<Missing>();
        foreach (var piece in wanted)
        {
            if (places.TryGetValue((piece.Hash, piece.Length), out var from)) known.Add((piece, from));
            else if (missing.Count > 0 && missing[^1] is var before && piece.Start - (before.Start + before.Length) <= gap) missing[^1] = new(before.Start, piece.Start + piece.Length - before.Start);
            else missing.Add(new(piece.Start, piece.Length));
        }
        return new(wanted.Sum(p => (long)p.Length), known, missing);
    }
}
