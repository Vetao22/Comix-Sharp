using System.IO.Compression;
using System.Text;

namespace ComixRecomp.Core.Remaster;

/// <summary>Minimal pure-C# 8-bit RGB/RGBA PNG decoder for community override textures and external AI outputs.</summary>
public static class PngDecoder
{
    public static bool TryLoadRgba(string path, out uint[] rgba, out int width, out int height)
    {
        rgba = Array.Empty<uint>();
        width = 0;
        height = 0;
        if (!File.Exists(path)) return false;

        try
        {
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < 33 ||
                file[0] != 0x89 || file[1] != 0x50 || file[2] != 0x4E || file[3] != 0x47 ||
                file[4] != 0x0D || file[5] != 0x0A || file[6] != 0x1A || file[7] != 0x0A)
                return false;

            int pos = 8;
            byte bitDepth = 0, colorType = 0;
            using var idat = new MemoryStream();

            while (pos + 12 <= file.Length)
            {
                uint len = ReadBE32(file, pos);
                string type = Encoding.ASCII.GetString(file, pos + 4, 4);
                int dataOff = pos + 8;
                if (dataOff + len + 4 > (uint)file.Length) break;

                if (type == "IHDR" && len >= 13)
                {
                    width = (int)ReadBE32(file, dataOff);
                    height = (int)ReadBE32(file, dataOff + 4);
                    bitDepth = file[dataOff + 8];
                    colorType = file[dataOff + 9];
                    if (bitDepth != 8 || (colorType != 2 && colorType != 6) || file[dataOff + 12] != 0)
                        return false;
                }
                else if (type == "IDAT")
                {
                    idat.Write(file, dataOff, (int)len);
                }
                else if (type == "IEND")
                {
                    break;
                }

                pos = dataOff + (int)len + 4;
            }

            if (width <= 0 || height <= 0 || idat.Length == 0)
                return false;

            int bpp = colorType == 6 ? 4 : 3;
            int stride = width * bpp;
            byte[] scanlines = new byte[(stride + 1) * height];

            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            {
                int total = 0;
                while (total < scanlines.Length)
                {
                    int n = z.Read(scanlines, total, scanlines.Length - total);
                    if (n <= 0) break;
                    total += n;
                }
                if (total < scanlines.Length) return false;
            }

            byte[] recon = new byte[height * stride];
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * (stride + 1);
                byte filter = scanlines[srcRow];
                int dstRow = y * stride;
                int prevRow = (y - 1) * stride;

                for (int i = 0; i < stride; i++)
                {
                    byte x = scanlines[srcRow + 1 + i];
                    byte a = i >= bpp ? recon[dstRow + i - bpp] : (byte)0;
                    byte b = y > 0 ? recon[prevRow + i] : (byte)0;
                    byte c = (y > 0 && i >= bpp) ? recon[prevRow + i - bpp] : (byte)0;

                    recon[dstRow + i] = filter switch
                    {
                        0 => x,
                        1 => (byte)(x + a),
                        2 => (byte)(x + b),
                        3 => (byte)(x + ((a + b) >> 1)),
                        4 => (byte)(x + Paeth(a, b, c)),
                        _ => x,
                    };
                }
            }

            rgba = new uint[width * height];
            for (int y = 0; y < height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int p = row + x * bpp;
                    byte r = recon[p];
                    byte g = recon[p + 1];
                    byte bl = recon[p + 2];
                    byte a = bpp == 4 ? recon[p + 3] : (byte)255;
                    rgba[y * width + x] = (uint)(r | (g << 8) | (bl << 16) | (a << 24));
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static uint ReadBE32(byte[] d, int o)
        => ((uint)d[o] << 24) | ((uint)d[o + 1] << 16) | ((uint)d[o + 2] << 8) | d[o + 3];

    private static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }
}
