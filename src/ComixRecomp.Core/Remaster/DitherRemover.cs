using System.Runtime.CompilerServices;

namespace ComixRecomp.Core.Remaster;

/// <summary>
/// Removes Mega Drive 2x2 checkerboard and vertical-bar color/alpha dithering
/// while protecting sharp 1px dark India-ink outlines and high-contrast comic details.
/// </summary>
public static class DitherRemover
{
    public static uint[] RemoveDithering(uint[] srcRgba, int width, int height, bool hasAlpha)
    {
        if (width < 3 || height < 3 || srcRgba.Length < width * height)
            return (uint[])srcRgba.Clone();

        var dst = new uint[width * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = y * width + x;
                uint c = srcRgba[idx];

                uint l = SampleClamp(srcRgba, width, height, x - 1, y);
                uint r = SampleClamp(srcRgba, width, height, x + 1, y);
                uint u = SampleClamp(srcRgba, width, height, x, y - 1);
                uint d = SampleClamp(srcRgba, width, height, x, y + 1);
                uint ul = SampleClamp(srcRgba, width, height, x - 1, y - 1);
                uint ur = SampleClamp(srcRgba, width, height, x + 1, y - 1);
                uint dl = SampleClamp(srcRgba, width, height, x - 1, y + 1);
                uint dr = SampleClamp(srcRgba, width, height, x + 1, y + 1);

                if (hasAlpha)
                {
                    int ca = Alpha(c);
                    int la = Alpha(l), ra = Alpha(r), ua = Alpha(u), da = Alpha(d);
                    int ula = Alpha(ul), ura = Alpha(ur), dla = Alpha(dl), dra = Alpha(dr);

                    // Checkerboard alpha dither (2x2 alternating opaque & transparent pixels)
                    bool chkOpaq = ca > 128 && la < 32 && ra < 32 && ua < 32 && da < 32;
                    bool chkTrans = ca < 32 && la > 128 && ra > 128 && ua > 128 && da > 128;

                    if (chkOpaq && ((ula > 128 ? 1 : 0) + (ura > 128 ? 1 : 0) + (dla > 128 ? 1 : 0) + (dra > 128 ? 1 : 0)) >= 2)
                    {
                        dst[idx] = WithAlpha(c, 132);
                        continue;
                    }
                    if (chkTrans && ((ula < 32 ? 1 : 0) + (ura < 32 ? 1 : 0) + (dla < 32 ? 1 : 0) + (dra < 32 ? 1 : 0)) >= 2)
                    {
                        dst[idx] = BlendOpaqueNeighbors(l, r, u, d, 124);
                        continue;
                    }

                    // Vertical-bar transparency dither (alternating opaque/empty columns)
                    bool vbarOpaq = ca > 128 && la < 32 && ra < 32 && (ua > 128 || da > 128);
                    bool vbarTrans = ca < 32 && la > 128 && ra > 128 && (ua < 32 || da < 32);
                    if (vbarOpaq && !IsDarkInk(c))
                    {
                        dst[idx] = WithAlpha(c, 136);
                        continue;
                    }
                    if (vbarTrans && SimilarColor(l, r) < 95)
                    {
                        dst[idx] = BlendOpaqueNeighbors(l, r, l, r, 120);
                        continue;
                    }

                    if (ca < 32)
                    {
                        dst[idx] = c;
                        continue;
                    }
                }

                // Do not smear crisp black/very dark India-ink outlines or bright 1px specular text
                if (IsDarkInk(c) && (SimilarColor(c, ul) > 45 || SimilarColor(c, l) > 45))
                {
                    dst[idx] = c;
                    continue;
                }

                // 1) Detect 2x2 checkerboard color dithering
                bool lrMatch = SimilarColor(l, r) < 28;
                bool udMatch = SimilarColor(u, d) < 28;
                if (lrMatch && udMatch && SimilarColor(l, u) < 38)
                {
                    int diffCross = ColorDist(c, l);
                    if (diffCross > 16 && diffCross < 230)
                    {
                        int diagVotes = 0;
                        if (SimilarColor(c, ul) < 34) diagVotes++;
                        if (SimilarColor(c, ur) < 34) diagVotes++;
                        if (SimilarColor(c, dl) < 34) diagVotes++;
                        if (SimilarColor(c, dr) < 34) diagVotes++;

                        if (diagVotes >= 3 && AllOpaque(l, r, u, d))
                        {
                            uint crossAvg = Avg4(l, r, u, d);
                            dst[idx] = Lerp50(c, crossAvg);
                            continue;
                        }
                    }
                }

                // 2) Detect Mega Drive vertical-bar color dithering (alternating columns with vertical continuity)
                if (lrMatch && SimilarColor(c, u) < 32 && SimilarColor(c, d) < 32)
                {
                    int diffHoriz = ColorDist(c, l);
                    if (diffHoriz > 16 && diffHoriz < 210 && Alpha(l) > 128 && Alpha(r) > 128 &&
                        SimilarColor(l, u) > 16)
                    {
                        uint horizAvg = Lerp50(l, r);
                        dst[idx] = Lerp50(c, horizAvg);
                        continue;
                    }
                }

                dst[idx] = c;
            }
        }

        return dst;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SampleClamp(uint[] buf, int w, int h, int x, int y)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        return buf[y * w + x];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Alpha(uint c) => (int)((c >> 24) & 0xFF);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint WithAlpha(uint c, byte a) => (c & 0x00FFFFFFu) | ((uint)a << 24);

    private static bool IsDarkInk(uint c)
    {
        int r = (int)(c & 0xFF), g = (int)((c >> 8) & 0xFF), b = (int)((c >> 16) & 0xFF);
        int maxCh = Math.Max(r, Math.Max(g, b));
        return maxCh < 56 && (r * 30 + g * 59 + b * 11) < 4200 && Alpha(c) > 128;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ColorDist(uint a, uint b)
    {
        if (Alpha(a) < 32 || Alpha(b) < 32) return 999;
        int dr = Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF));
        int dg = Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF));
        int db = Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF));
        return (dr * 3 + dg * 4 + db * 2) / 9;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SimilarColor(uint a, uint b) => ColorDist(a, b);

    private static bool AllOpaque(uint a, uint b, uint c, uint d)
        => Alpha(a) > 128 && Alpha(b) > 128 && Alpha(c) > 128 && Alpha(d) > 128;

    private static uint Avg4(uint a, uint b, uint c, uint d)
    {
        int r = (int)((a & 0xFF) + (b & 0xFF) + (c & 0xFF) + (d & 0xFF)) >> 2;
        int g = (int)(((a >> 8) & 0xFF) + ((b >> 8) & 0xFF) + ((c >> 8) & 0xFF) + ((d >> 8) & 0xFF)) >> 2;
        int bl = (int)(((a >> 16) & 0xFF) + ((b >> 16) & 0xFF) + ((c >> 16) & 0xFF) + ((d >> 16) & 0xFF)) >> 2;
        int al = (Alpha(a) + Alpha(b) + Alpha(c) + Alpha(d)) >> 2;
        return (uint)(r | (g << 8) | (bl << 16) | (al << 24));
    }

    private static uint Lerp50(uint a, uint b)
    {
        int r = ((int)(a & 0xFF) + (int)(b & 0xFF)) >> 1;
        int g = ((int)((a >> 8) & 0xFF) + (int)((b >> 8) & 0xFF)) >> 1;
        int bl = ((int)((a >> 16) & 0xFF) + (int)((b >> 16) & 0xFF)) >> 1;
        int al = (Alpha(a) + Alpha(b)) >> 1;
        return (uint)(r | (g << 8) | (bl << 16) | (al << 24));
    }

    private static uint BlendOpaqueNeighbors(uint a, uint b, uint c, uint d, byte targetAlpha)
    {
        int sr = 0, sg = 0, sb = 0, cnt = 0;
        foreach (uint n in new[] { a, b, c, d })
        {
            if (Alpha(n) < 32) continue;
            sr += (int)(n & 0xFF);
            sg += (int)((n >> 8) & 0xFF);
            sb += (int)((n >> 16) & 0xFF);
            cnt++;
        }
        if (cnt == 0) return 0;
        return (uint)((sr / cnt) | ((sg / cnt) << 8) | ((sb / cnt) << 16) | ((int)targetAlpha << 24));
    }
}
