using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ComixRecomp.Core.Remaster;

namespace ComixRecomp.App.Services;

/// <summary>
/// Generates a live 2x split-screen (Original vs Remastered) preview image in Settings
/// from a real Comix Zone gameplay frame, reflecting De-Dithering,
/// Adaptive Vector Ink Outline, Selective Bloom, Saturation, and Scanlines.
/// </summary>
public sealed class ShaderPreviewRenderer
{
    public const int SourceWidth = 320;
    public const int SourceHeight = 224;
    public const int PreviewWidth = 640;
    public const int PreviewHeight = 448;

    private byte[]? _baseBgra;
    private byte[]? _deDitherBgra;
    private float[]? _smoothGrad;
    private float[]? _bloomR;
    private float[]? _bloomG;
    private float[]? _bloomB;
    private bool _initAttempted;

    public WriteableBitmap? Render(
        bool remaster,
        float inkStrength,
        float saturation,
        float scanlineIntensity,
        bool vectorInk = true,
        bool selectiveBloom = true,
        bool deDither = true)
    {
        EnsureInitialized();
        if (_baseBgra == null || _smoothGrad == null
            || _bloomR == null || _bloomG == null || _bloomB == null)
            return null;

        int sw = SourceWidth;
        int sh = SourceHeight;
        int pw = PreviewWidth;
        int ph = PreviewHeight;
        var outBytes = new byte[pw * ph * 4];
        byte[] origSrc = _baseBgra;
        byte[] workSrc = (deDither && _deDitherBgra != null) ? _deDitherBgra : _baseBgra;
        float[] gradArr = _smoothGrad;
        float[] blR = _bloomR;
        float[] blG = _bloomG;
        float[] blB = _bloomB;

        int splitX = pw / 2;
        float inkClamp = Math.Clamp(inkStrength, 0f, 1f);
        bool hasScanlines = scanlineIntensity > 0.001f;
        float scanRowMul = 1f - scanlineIntensity * 0.35f;

        for (int sy = 0; sy < sh; sy++)
        {
            int dy0 = sy * 2;
            int dy1 = dy0 + 1;
            int srcRowOffset = sy * sw;
            int dstRow0 = dy0 * pw * 4;
            int dstRow1 = dy1 * pw * 4;

            for (int sx = 0; sx < sw; sx++)
            {
                int srcIdx = srcRowOffset + sx;
                int sp = srcIdx * 4;

                byte origB = origSrc[sp];
                byte origG = origSrc[sp + 1];
                byte origR = origSrc[sp + 2];

                float baseB = workSrc[sp] / 255f;
                float baseG = workSrc[sp + 1] / 255f;
                float baseR = workSrc[sp + 2] / 255f;

                for (int sub = 0; sub < 2; sub++)
                {
                    int dx = sx * 2 + sub;
                    int dp0 = dstRow0 + dx * 4;
                    int dp1 = dstRow1 + dx * 4;

                    if (dx == splitX - 1 || dx == splitX)
                    {
                        outBytes[dp0] = 0x00; outBytes[dp0 + 1] = 0xD4; outBytes[dp0 + 2] = 0xFF; outBytes[dp0 + 3] = 0xFF;
                        outBytes[dp1] = 0x00; outBytes[dp1 + 1] = 0xD4; outBytes[dp1 + 2] = 0xFF; outBytes[dp1 + 3] = 0xFF;
                        continue;
                    }

                    if (dx < splitX - 1)
                    {
                        outBytes[dp0] = origB; outBytes[dp0 + 1] = origG; outBytes[dp0 + 2] = origR; outBytes[dp0 + 3] = 0xFF;
                        outBytes[dp1] = origB; outBytes[dp1 + 1] = origG; outBytes[dp1 + 2] = origR; outBytes[dp1 + 3] = 0xFF;
                        continue;
                    }

                    for (int rowSub = 0; rowSub < 2; rowSub++)
                    {
                        int dp = rowSub == 0 ? dp0 : dp1;
                        float pr = baseR, pg = baseG, pb = baseB;

                        if (remaster)
                        {
                            float effInk = inkClamp;
                            if (vectorInk)
                            {
                                float inkAmt = Math.Clamp(gradArr[srcIdx] * 0.85f * effInk, 0f, 0.90f);
                                pr += (0.03f - pr) * inkAmt;
                                pg += (0.025f - pg) * inkAmt;
                                pb += (0.045f - pb) * inkAmt;
                            }
                            else
                            {
                                float inkMul = 1f - gradArr[srcIdx] * effInk * 0.32f;
                                pr *= inkMul;
                                pg *= inkMul;
                                pb *= inkMul;
                            }

                            float l = 0.299f * pr + 0.587f * pg + 0.114f * pb;
                            pr = Math.Clamp(l + (pr - l) * saturation, 0f, 1f);
                            pg = Math.Clamp(l + (pg - l) * saturation, 0f, 1f);
                            pb = Math.Clamp(l + (pb - l) * saturation, 0f, 1f);
                        }

                        if (selectiveBloom)
                        {
                            float br = Math.Clamp(blR[srcIdx] * 0.72f, 0f, 0.85f);
                            float bg = Math.Clamp(blG[srcIdx] * 0.72f, 0f, 0.85f);
                            float bb = Math.Clamp(blB[srcIdx] * 0.72f, 0f, 0.85f);
                            pr = 1f - (1f - pr) * (1f - br);
                            pg = 1f - (1f - pg) * (1f - bg);
                            pb = 1f - (1f - pb) * (1f - bb);
                        }

                        if (hasScanlines && rowSub == 1)
                        {
                            pr *= scanRowMul;
                            pg *= scanRowMul;
                            pb *= scanRowMul;
                        }

                        outBytes[dp] = (byte)Math.Clamp((int)MathF.Round(pb * 255f), 0, 255);
                        outBytes[dp + 1] = (byte)Math.Clamp((int)MathF.Round(pg * 255f), 0, 255);
                        outBytes[dp + 2] = (byte)Math.Clamp((int)MathF.Round(pr * 255f), 0, 255);
                        outBytes[dp + 3] = 0xFF;
                    }
                }
            }
        }

        var wb = new WriteableBitmap(new PixelSize(pw, ph), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var fb = wb.Lock())
        {
            int rowBytes = pw * 4;
            for (int y = 0; y < ph; y++)
            {
                IntPtr dstRow = IntPtr.Add(fb.Address, y * fb.RowBytes);
                Marshal.Copy(outBytes, y * rowBytes, dstRow, rowBytes);
            }
        }
        return wb;
    }

    private void EnsureInitialized()
    {
        if (_initAttempted) return;
        _initAttempted = true;

        try
        {
            var uri = new Uri("avares://ComixSharp/Assets/GameplayPreview.png");
            if (!AssetLoader.Exists(uri)) return;

            using Stream stream = AssetLoader.Open(uri);
            using var full = new Bitmap(stream);
            Bitmap? scaled = null;
            Bitmap sourceBmp = full;
            if (full.PixelSize.Width != SourceWidth || full.PixelSize.Height != SourceHeight)
            {
                scaled = full.CreateScaledBitmap(new PixelSize(SourceWidth, SourceHeight), BitmapInterpolationMode.None);
                sourceBmp = scaled;
            }

            var tmp = new WriteableBitmap(new PixelSize(SourceWidth, SourceHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            var bgra = new byte[SourceWidth * SourceHeight * 4];
            using (var fb = tmp.Lock())
            {
                sourceBmp.CopyPixels(fb, AlphaFormat.Opaque);
                int rowBytes = SourceWidth * 4;
                for (int y = 0; y < SourceHeight; y++)
                {
                    IntPtr srcRow = IntPtr.Add(fb.Address, y * fb.RowBytes);
                    Marshal.Copy(srcRow, bgra, y * rowBytes, rowBytes);
                }
            }
            tmp.Dispose();
            scaled?.Dispose();

            int count = SourceWidth * SourceHeight;
            var lum = new float[count];
            var sat = new float[count];
            for (int i = 0; i < count; i++)
            {
                int p = i * 4;
                float b = bgra[p] / 255f;
                float g = bgra[p + 1] / 255f;
                float r = bgra[p + 2] / 255f;
                lum[i] = 0.299f * r + 0.587f * g + 0.114f * b;
                float mx = Math.Max(r, Math.Max(g, b));
                float mn = Math.Min(r, Math.Min(g, b));
                sat[i] = (mx - mn) / Math.Max(mx, 0.001f);
            }

            // Edge gradient for Ink Outline
            var smooth = new float[count];
            for (int y = 0; y < SourceHeight; y++)
            {
                int yU = Math.Max(0, y - 1);
                int yD = Math.Min(SourceHeight - 1, y + 1);
                for (int x = 0; x < SourceWidth; x++)
                {
                    int xL = Math.Max(0, x - 1);
                    int xR = Math.Min(SourceWidth - 1, x + 1);
                    float grad = MathF.Abs(lum[y * SourceWidth + xL] - lum[y * SourceWidth + xR])
                               + MathF.Abs(lum[yU * SourceWidth + x] - lum[yD * SourceWidth + x]);
                    smooth[y * SourceWidth + x] = Smoothstep(0.18f, 0.65f, grad);
                }
            }

            // Selective bloom pre-blur (excluding white page borders)
            var rawR = new float[count];
            var rawG = new float[count];
            var rawB = new float[count];
            for (int i = 0; i < count; i++)
            {
                float mask = Smoothstep(0.52f, 0.85f, lum[i]) * Smoothstep(0.18f, 0.45f, sat[i]);
                if (mask > 0.01f)
                {
                    int p = i * 4;
                    rawR[i] = (bgra[p + 2] / 255f) * mask;
                    rawG[i] = (bgra[p + 1] / 255f) * mask;
                    rawB[i] = (bgra[p] / 255f) * mask;
                }
            }

            var blR = new float[count];
            var blG = new float[count];
            var blB = new float[count];
            for (int y = 0; y < SourceHeight; y++)
            {
                for (int x = 0; x < SourceWidth; x++)
                {
                    float sr = 0, sg = 0, sb = 0, wSum = 0;
                    for (int oy = -4; oy <= 4; oy += 2)
                    {
                        int sy = Math.Clamp(y + oy, 0, SourceHeight - 1);
                        for (int ox = -4; ox <= 4; ox += 2)
                        {
                            int sx = Math.Clamp(x + ox, 0, SourceWidth - 1);
                            float w = MathF.Exp(-(ox * ox + oy * oy) / 10f);
                            int si = sy * SourceWidth + sx;
                            sr += rawR[si] * w;
                            sg += rawG[si] * w;
                            sb += rawB[si] * w;
                            wSum += w;
                        }
                    }
                    int di = y * SourceWidth + x;
                    blR[di] = sr / wSum;
                    blG[di] = sg / wSum;
                    blB[di] = sb / wSum;
                }
            }

            _baseBgra = bgra;
            _smoothGrad = smooth;
            _bloomR = blR;
            _bloomG = blG;
            _bloomB = blB;

            // Precompute De-Dithered & AI 4x -> 2x super-sampled preview buffers
            var srcRgba = new uint[count];
            for (int i = 0; i < count; i++)
            {
                int p = i * 4;
                srcRgba[i] = (uint)(bgra[p + 2] | (bgra[p + 1] << 8) | (bgra[p] << 16) | (0xFF << 24));
            }

            uint[] deDitherRgba = DitherRemover.RemoveDithering(srcRgba, SourceWidth, SourceHeight, hasAlpha: false);
            var ddBgra = new byte[bgra.Length];
            for (int i = 0; i < count; i++)
            {
                uint c = deDitherRgba[i];
                int p = i * 4;
                ddBgra[p] = (byte)((c >> 16) & 0xFF);
                ddBgra[p + 1] = (byte)((c >> 8) & 0xFF);
                ddBgra[p + 2] = (byte)(c & 0xFF);
                ddBgra[p + 3] = 0xFF;
            }
            _deDitherBgra = ddBgra;
        }
        catch
        {
            _baseBgra = null;
            _smoothGrad = null;
        }
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
