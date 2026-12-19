using System.Buffers.Binary;
using System.IO.Compression;

namespace ComixRecomp.Core.Video;

/// <summary>Zero-dependency PNG writer for RGBA8 framebuffers (used for save-state screenshots and tests).</summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(ReadOnlySpan<byte> data, uint seed = 0xFFFFFFFFu)
    {
        uint c = seed;
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }

    public static void SaveRgba(string path, ReadOnlySpan<uint> rgba, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        WriteEncoded(fs, rgba, width, height, includeAlpha: false);
    }

    public static void SaveRgbaWithAlpha(string path, ReadOnlySpan<uint> rgba, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        WriteEncoded(fs, rgba, width, height, includeAlpha: true);
    }

    public static void WriteRgba(Stream stream, ReadOnlySpan<uint> rgba, int width, int height)
        => WriteEncoded(stream, rgba, width, height, includeAlpha: false);

    private static void WriteEncoded(Stream stream, ReadOnlySpan<uint> rgba, int width, int height, bool includeAlpha)
    {
        stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;
        ihdr[9] = includeAlpha ? (byte)6 : (byte)2;
        ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(stream, "IHDR"u8, ihdr);

        int bpp = includeAlpha ? 4 : 3;
        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + width * bpp];
            for (int y = 0; y < height; y++)
            {
                row[0] = 0;
                int src = y * width;
                int dst = 1;
                for (int x = 0; x < width; x++)
                {
                    uint px = rgba[src + x];
                    row[dst++] = (byte)(px & 0xFF);
                    row[dst++] = (byte)((px >> 8) & 0xFF);
                    row[dst++] = (byte)((px >> 16) & 0xFF);
                    if (includeAlpha)
                        row[dst++] = (byte)((px >> 24) & 0xFF);
                }
                zlib.Write(row);
            }
        }
        WriteChunk(stream, "IDAT"u8, idatMs.ToArray());
        WriteChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, payload.Length);
        s.Write(len);
        s.Write(type);
        s.Write(payload);
        uint crc = Crc32(payload, Crc32(type)) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }
}
