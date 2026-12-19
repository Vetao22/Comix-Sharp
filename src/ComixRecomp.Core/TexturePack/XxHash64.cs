using System.Buffers.Binary;

namespace ComixRecomp.Core.TexturePack;

/// <summary>
/// Deterministic 64-bit XXHash64 used to deduplicate canonical VDP tiles,
/// composite sprites, and background panels across dumps and runtime lookups.
/// </summary>
public static class XxHash64
{
    private const ulong Prime1 = 11400714785074694791UL;
    private const ulong Prime2 = 14029467366897019727UL;
    private const ulong Prime3 = 1609587929392839161UL;
    private const ulong Prime4 = 9650029242287828579UL;
    private const ulong Prime5 = 2870177450012600261UL;

    public static ulong Compute(ReadOnlySpan<byte> data, ulong seed = 0)
    {
        int len = data.Length;
        int offset = 0;
        ulong h64;

        if (len >= 32)
        {
            ulong v1 = seed + Prime1 + Prime2;
            ulong v2 = seed + Prime2;
            ulong v3 = seed;
            ulong v4 = seed - Prime1;

            int limit = len - 32;
            while (offset <= limit)
            {
                v1 = Round(v1, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8)));
                v2 = Round(v2, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset + 8, 8)));
                v3 = Round(v3, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset + 16, 8)));
                v4 = Round(v4, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset + 24, 8)));
                offset += 32;
            }

            h64 = RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);
            h64 = MergeRound(h64, v1);
            h64 = MergeRound(h64, v2);
            h64 = MergeRound(h64, v3);
            h64 = MergeRound(h64, v4);
        }
        else
        {
            h64 = seed + Prime5;
        }

        h64 += (ulong)len;

        while (offset + 8 <= len)
        {
            ulong k1 = Round(0, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(offset, 8)));
            h64 ^= k1;
            h64 = RotateLeft(h64, 27) * Prime1 + Prime4;
            offset += 8;
        }

        while (offset + 4 <= len)
        {
            h64 ^= BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)) * Prime1;
            h64 = RotateLeft(h64, 23) * Prime2 + Prime3;
            offset += 4;
        }

        while (offset < len)
        {
            h64 ^= data[offset] * Prime5;
            h64 = RotateLeft(h64, 11) * Prime1;
            offset++;
        }

        h64 ^= h64 >> 33;
        h64 *= Prime2;
        h64 ^= h64 >> 29;
        h64 *= Prime3;
        h64 ^= h64 >> 32;
        return h64;
    }

    public static string ComputeHex(ReadOnlySpan<byte> data, ulong seed = 0)
        => Compute(data, seed).ToString("X16");

    private static ulong Round(ulong acc, ulong input)
    {
        acc += input * Prime2;
        acc = RotateLeft(acc, 31);
        acc *= Prime1;
        return acc;
    }

    private static ulong MergeRound(ulong acc, ulong val)
    {
        val = Round(0, val);
        acc ^= val;
        acc = acc * Prime1 + Prime4;
        return acc;
    }

    private static ulong RotateLeft(ulong value, int count)
        => (value << count) | (value >> (64 - count));
}
