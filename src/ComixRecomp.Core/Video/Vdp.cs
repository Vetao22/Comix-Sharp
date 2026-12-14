using System.Runtime.CompilerServices;

namespace ComixRecomp.Core.Video;

/// <summary>Sega Mega Drive YM7101 VDP with fast scanline renderer, widescreen expansion, all 3 DMA modes, Window, and Shadow/Highlight.</summary>
public sealed class Vdp
{
    public const int ScreenWidth = 320;
    public const int ScreenHeight = 224;
    public const int MaxViewportWidth = 400; // 16:9 widescreen (400x224)

    // Authentic Mega Drive non-linear 3-bit DAC lookup tables
    private static readonly byte[] NormalLut = { 0, 52, 87, 116, 144, 172, 206, 255 };
    private static readonly byte[] ShadowLut = { 0, 29, 52, 70, 87, 101, 116, 130 };
    private static readonly byte[] HighlightLut = { 130, 144, 158, 172, 187, 206, 228, 255 };

    public readonly byte[] Vram = new byte[0x10000];
    public readonly ushort[] Cram = new ushort[64];
    public readonly ushort[] Vsram = new ushort[40];
    public readonly byte[] Regs = new byte[24];

    public int ViewportWidth { get; private set; } = ScreenWidth;
    public uint[] Framebuffer { get; private set; } = new uint[ScreenWidth * ScreenHeight];
    /// <summary>Per-pixel semantic layer mask: 0=Backdrop, 64=Plane B, 128=Plane A/Window, 255=Sprite.</summary>
    public byte[] LayerMap { get; private set; } = new byte[ScreenWidth * ScreenHeight];

    private readonly uint[,] _palRgba = new uint[3, 64];

    private byte _code;
    private ushort _addr;
    private bool _pending;
    private bool _dmaFillPending;
    private ushort _readBuf;

    public bool InVBlank { get; set; }
    public bool InHBlank { get; set; }
    public bool VIntPending { get; set; }
    public bool SpriteOverflow { get; set; }
    public bool SpriteCollision { get; set; }
    public bool OddFrame { get; set; }

    public int HIntCounter { get; set; }
    public bool HIntEnabled => (Regs[0] & 0x10) != 0;
    public bool VIntEnabled => (Regs[1] & 0x20) != 0;
    public bool DisplayEnabled => (Regs[1] & 0x40) != 0;
    public bool IsH40 => (Regs[12] & 1) != 0;
    public bool ShadowHighlight => (Regs[12] & 8) != 0;

    public Func<uint, ushort>? Read68kWord;
    public Action? OnVIntChanged;

    // Pre-sized to MaxViewportWidth for zero-allocation widescreen switching
    private readonly byte[] _bgColor = new byte[MaxViewportWidth];
    private readonly byte[] _bgPrio = new byte[MaxViewportWidth];
    private readonly byte[] _bgLayer = new byte[MaxViewportWidth];
    private readonly byte[] _bgShBright = new byte[MaxViewportWidth];
    private readonly byte[] _sprColor = new byte[MaxViewportWidth];
    private readonly byte[] _sprPrio = new byte[MaxViewportWidth];
    private readonly byte[] _sprDrawn = new byte[MaxViewportWidth];
    private readonly byte[] _sprIsHud = new byte[MaxViewportWidth];

    public void SetViewportWidth(int width)
    {
        int w = width >= 380 ? 400 : width >= 340 ? 360 : 320;
        if (w == ViewportWidth) return;
        ViewportWidth = w;
        Framebuffer = new uint[w * ScreenHeight];
        LayerMap = new byte[w * ScreenHeight];
    }

    public void Reset()
    {
        Array.Clear(Vram);
        Array.Clear(Cram);
        Array.Clear(Vsram);
        Array.Clear(Regs);
        Array.Clear(Framebuffer);
        Array.Clear(LayerMap);
        for (int i = 0; i < 64; i++) UpdateCramColor(i);
        _code = 0; _addr = 0; _pending = false; _dmaFillPending = false; _readBuf = 0;
        InVBlank = InHBlank = VIntPending = SpriteOverflow = SpriteCollision = OddFrame = false;
        HIntCounter = 0;
    }

    private void UpdateCramColor(int idx)
    {
        ushort v = Cram[idx];
        int r = (v >> 1) & 7;
        int g = (v >> 5) & 7;
        int b = (v >> 9) & 7;
        _palRgba[0, idx] = PackRgba(NormalLut[r], NormalLut[g], NormalLut[b]);
        _palRgba[1, idx] = PackRgba(ShadowLut[r], ShadowLut[g], ShadowLut[b]);
        _palRgba[2, idx] = PackRgba(HighlightLut[r], HighlightLut[g], HighlightLut[b]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint PackRgba(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16) | (0xFF << 24));

    public ushort ReadControl()
    {
        _pending = false;
        ushort st = 0x3400;
        if (VIntPending) st |= 0x0080;
        if (SpriteOverflow) st |= 0x0040;
        if (SpriteCollision) st |= 0x0020;
        if (OddFrame) st |= 0x0010;
        if (InVBlank) st |= 0x0008;
        if (InHBlank) st |= 0x0004;
        SpriteOverflow = false;
        SpriteCollision = false;
        return st;
    }

    public ushort ReadHvCounter(int scanline, int cycleInLine)
    {
        int v = scanline > 0xEA ? scanline - 6 : scanline;
        int h = (cycleInLine * 256 / 488) & 0xFF;
        return (ushort)(((v & 0xFF) << 8) | (h & 0xFF));
    }

    public void WriteControl(ushort val)
    {
        if (!_pending && (val & 0xC000) == 0x8000)
        {
            int reg = (val >> 8) & 0x1F;
            byte data = (byte)(val & 0xFF);
            if (reg < 24)
            {
                bool prevVint = VIntEnabled;
                Regs[reg] = data;
                if (reg == 1 && !prevVint && VIntEnabled && VIntPending)
                    OnVIntChanged?.Invoke();
            }
            _code = 0;
            _addr = 0;
            return;
        }

        if (!_pending)
        {
            _addr = (ushort)((_addr & 0xC000) | (val & 0x3FFF));
            _code = (byte)((_code & 0x3C) | ((val >> 14) & 3));
            _pending = true;
        }
        else
        {
            _addr = (ushort)((_addr & 0x3FFF) | ((val & 3) << 14));
            _code = (byte)((_code & 3) | ((val >> 2) & 0x3C));
            _pending = false;

            if ((_code & 0x20) != 0 && (Regs[1] & 0x10) != 0)
            {
                int dmaMode = Regs[23] >> 6;
                if (dmaMode == 2) _dmaFillPending = true;
                else if (dmaMode == 3) ExecDmaCopy();
                else ExecDma68k();
            }
            else if ((_code & 1) == 0)
            {
                PrefetchRead();
            }
        }
    }

    public ushort ReadData()
    {
        _pending = false;
        ushort res = _readBuf;
        PrefetchRead();
        return res;
    }

    private void PrefetchRead()
    {
        switch (_code & 0xF)
        {
            case 0:
                {
                    int a = _addr & 0xFFFE;
                    _readBuf = (ushort)((Vram[a] << 8) | Vram[a + 1]);
                    break;
                }
            case 4:
                {
                    int idx = (_addr >> 1) & 0x3F;
                    _readBuf = idx < 40 ? Vsram[idx] : (ushort)0;
                    break;
                }
            case 8:
                _readBuf = Cram[(_addr >> 1) & 0x3F];
                break;
            default:
                _readBuf = 0;
                break;
        }
        _addr = (ushort)(_addr + Regs[15]);
    }

    public void WriteData(ushort val)
    {
        _pending = false;
        if (_dmaFillPending)
        {
            _dmaFillPending = false;
            ExecDmaFill(val);
            return;
        }
        WriteDataInternal(val);
    }

    private void WriteDataInternal(ushort val)
    {
        switch (_code & 0xF)
        {
            case 1:
                {
                    int a = _addr & 0xFFFE;
                    if ((_addr & 1) != 0)
                    {
                        Vram[a] = (byte)val;
                        Vram[a + 1] = (byte)(val >> 8);
                    }
                    else
                    {
                        Vram[a] = (byte)(val >> 8);
                        Vram[a + 1] = (byte)val;
                    }
                    break;
                }
            case 3:
                {
                    int idx = (_addr >> 1) & 0x3F;
                    Cram[idx] = (ushort)(val & 0x0EEE);
                    UpdateCramColor(idx);
                    break;
                }
            case 5:
                {
                    int idx = (_addr >> 1) & 0x3F;
                    if (idx < 40) Vsram[idx] = (ushort)(val & 0x07FF);
                    break;
                }
        }
        _addr = (ushort)(_addr + Regs[15]);
    }

    private void ExecDma68k()
    {
        if (Read68kWord == null) return;
        int len = (Regs[20] << 8) | Regs[19];
        if (len == 0) len = 0x10000;
        uint src = (uint)(((Regs[23] & 0x7F) << 17) | (Regs[22] << 9) | (Regs[21] << 1));
        uint bank = src & 0xFE0000u;

        for (int i = 0; i < len; i++)
        {
            ushort w = Read68kWord(src);
            WriteDataInternal(w);
            src = bank | ((src + 2) & 0x1FFFFu);
        }

        Regs[19] = 0; Regs[20] = 0;
        Regs[21] = (byte)((src >> 1) & 0xFF);
        Regs[22] = (byte)((src >> 9) & 0xFF);
    }

    private void ExecDmaFill(ushort val)
    {
        int len = (Regs[20] << 8) | Regs[19];
        if (len == 0) len = 0x10000;
        byte lo = (byte)val;
        byte hi = (byte)(val >> 8);

        if ((_code & 0xF) == 1)
        {
            Vram[_addr] = lo;
            for (int i = 0; i < len; i++)
            {
                _addr = (ushort)(_addr + Regs[15]);
                Vram[_addr ^ 1] = hi;
            }
        }
        else
        {
            for (int i = 0; i < len; i++) WriteDataInternal(val);
        }
        Regs[19] = 0; Regs[20] = 0;
    }

    private void ExecDmaCopy()
    {
        int len = (Regs[20] << 8) | Regs[19];
        if (len == 0) len = 0x10000;
        ushort src = (ushort)((Regs[22] << 8) | Regs[21]);
        for (int i = 0; i < len; i++)
        {
            Vram[_addr ^ 1] = Vram[src ^ 1];
            src++;
            _addr = (ushort)(_addr + Regs[15]);
        }
        Regs[19] = 0; Regs[20] = 0;
        Regs[21] = (byte)(src & 0xFF);
        Regs[22] = (byte)(src >> 8);
    }

    // ---- Fast Scanline Renderer (supports 320, 360, 400 widescreen) ----------------------------
    public void RenderScanline(int y)
    {
        if (y < 0 || y >= ScreenHeight) return;
        int vpW = ViewportWidth;
        int rowOff = y * vpW;
        byte backdropIdx = (byte)(Regs[7] & 0x3F);

        if (!DisplayEnabled)
        {
            uint bg = _palRgba[0, backdropIdx];
            Array.Fill(Framebuffer, bg, rowOff, vpW);
            Array.Clear(LayerMap, rowOff, vpW);
            return;
        }

        bool h40 = IsH40;
        int activeW = h40 ? vpW : 256;
        int xPad = h40 ? 0 : (vpW - 256) / 2;
        int xOffset = h40 ? (vpW - 320) / 2 : 0;

        Array.Fill(_bgColor, backdropIdx, 0, activeW);
        Array.Clear(_bgPrio, 0, activeW);
        Array.Clear(_bgLayer, 0, activeW);
        Array.Clear(_bgShBright, 0, activeW);
        Array.Clear(_sprColor, 0, activeW);
        Array.Clear(_sprPrio, 0, activeW);
        Array.Clear(_sprDrawn, 0, activeW);
        Array.Clear(_sprIsHud, 0, activeW);

        int hTiles = (Regs[16] & 3) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };
        int vTiles = ((Regs[16] >> 4) & 3) switch { 0 => 32, 1 => 64, 3 => 128, _ => 32 };
        int hMask = hTiles * 8 - 1;
        int vMask = vTiles * 8 - 1;

        int hScrollBase = (Regs[13] & 0x3F) << 10;
        int hScrollOff = (Regs[11] & 3) switch
        {
            0 => 0,
            1 => (y & 7) * 4,
            2 => (y & ~7) * 4,
            _ => y * 4,
        };
        int hAddr = (hScrollBase + hScrollOff) & 0xFFFF;
        int hScrollA = ((Vram[hAddr] << 8) | Vram[(hAddr + 1) & 0xFFFF]) & 0x3FF;
        int hScrollB = ((Vram[(hAddr + 2) & 0xFFFF] << 8) | Vram[(hAddr + 3) & 0xFFFF]) & 0x3FF;
        bool colVScroll = (Regs[11] & 4) != 0;

        int planeBBase = (Regs[4] & 0x07) << 13;
        int planeABase = (Regs[2] & 0x38) << 10;
        int winBase = (Regs[3] & (h40 ? 0x3C : 0x3E)) << 10;
        int winTilesW = h40 ? 64 : 32;

        int whp = (Regs[17] & 0x1F) * 16;
        bool wRight = (Regs[17] & 0x80) != 0;
        int wvp = (Regs[18] & 0x1F) * 8;
        bool wDown = (Regs[18] & 0x80) != 0;
        bool fullRowWin = wDown ? (y >= wvp) : (y < wvp);

        RenderPlane(y, activeW, xOffset, planeBBase, hTiles, hMask, vMask, hScrollB, colVScroll, 1, false, 0, false, 0, 0, winTilesW, 64);
        RenderPlane(y, activeW, xOffset, planeABase, hTiles, hMask, vMask, hScrollA, colVScroll, 0, true, winBase, fullRowWin, whp, wRight ? 1 : 0, winTilesW, 128);
        RenderSprites(y, activeW, xOffset, h40);

        bool sh = ShadowHighlight;
        if (xPad > 0)
        {
            uint bg = _palRgba[0, backdropIdx];
            for (int x = 0; x < xPad; x++)
            {
                Framebuffer[rowOff + x] = bg;
                Framebuffer[rowOff + activeW + xPad + x] = bg;
                LayerMap[rowOff + x] = 0;
                LayerMap[rowOff + activeW + xPad + x] = 0;
            }
        }

        var fb = Framebuffer;
        var lmap = LayerMap;
        var bgC_arr = _bgColor;
        var bgP_arr = _bgPrio;
        var bgL_arr = _bgLayer;
        var bgSh_arr = _bgShBright;
        var spD_arr = _sprDrawn;
        var spC_arr = _sprColor;
        var spP_arr = _sprPrio;
        var spH_arr = _sprIsHud;

        if (!sh)
        {
            for (int x = 0; x < activeW; x++)
            {
                bool isSpr = spD_arr[x] != 0 && spP_arr[x] >= bgP_arr[x];
                byte finalC = isSpr ? spC_arr[x] : bgC_arr[x];
                fb[rowOff + xPad + x] = _palRgba[0, finalC & 0x3F];
                lmap[rowOff + xPad + x] = isSpr ? (spH_arr[x] != 0 ? (byte)192 : (byte)255) : bgL_arr[x];
            }
        }
        else
        {
            for (int x = 0; x < activeW; x++)
            {
                byte bgP = bgP_arr[x];
                int shade = (bgP != 0 || bgSh_arr[x] != 0) ? 0 : 1;
                byte finalC = bgC_arr[x];
                bool isSpr = false;
                if (spD_arr[x] != 0)
                {
                    byte spC = spC_arr[x];
                    byte spP = spP_arr[x];
                    if (spC == 0x3E)
                    {
                        if (spP >= bgP) shade = shade == 1 ? 0 : 2;
                    }
                    else if (spC == 0x3F)
                    {
                        if (spP >= bgP) shade = 1;
                    }
                    else if (spP >= bgP)
                    {
                        finalC = spC;
                        isSpr = true;
                        if (spP != 0 || (spC & 0x0F) == 14) shade = 0;
                    }
                }
                fb[rowOff + xPad + x] = _palRgba[shade, finalC & 0x3F];
                lmap[rowOff + xPad + x] = isSpr ? (spH_arr[x] != 0 ? (byte)192 : (byte)255) : bgL_arr[x];
            }
        }
    }

    private void RenderPlane(int y, int activeW, int xOffset, int tableBase, int hTiles, int hMask, int vMask,
        int hScroll, bool colVScroll, int vsramOffset, bool allowWin, int winBase, bool fullRowWin,
        int whp, int wRight, int winTilesW, byte layerId)
    {
        var vram = Vram;
        var bgColor = _bgColor;
        var bgPrio = _bgPrio;
        var bgLayer = _bgLayer;
        var bgShBright = _bgShBright;
        bool sh = ShadowHighlight;
        int fixedVScroll = Vsram[vsramOffset];

        int lastNtAddr = -1;
        int tileBase = 0;
        bool hFlip = false, vFlip = false;
        byte palShift = 0, prio = 0;

        for (int x = 0; x < activeW; x++)
        {
            int vx = x - xOffset;
            bool useWin = allowWin && vx >= 0 && vx < 320 && (fullRowWin || (wRight != 0 ? vx >= whp : vx < whp));
            int ntAddr;
            int fineX, fineY;

            if (useWin)
            {
                int tx = vx >> 3;
                int ty = y >> 3;
                ntAddr = (winBase + ((ty * winTilesW + tx) << 1)) & 0xFFFF;
                fineX = vx & 7;
                fineY = y & 7;
            }
            else
            {
                int vScroll;
                if (colVScroll)
                {
                    int col = vx >> 4;
                    int wrappedCol = col < 0 ? ((col % 20) + 20) % 20 : (col % 20);
                    vScroll = Vsram[wrappedCol * 2 + vsramOffset];
                }
                else
                {
                    vScroll = fixedVScroll;
                }
                int px = (vx - hScroll) & hMask;
                int py = (y + vScroll) & vMask;
                int tx = px >> 3;
                int ty = py >> 3;
                ntAddr = (tableBase + ((ty * hTiles + tx) << 1)) & 0xFFFF;
                fineX = px & 7;
                fineY = py & 7;
            }

            if (ntAddr != lastNtAddr)
            {
                lastNtAddr = ntAddr;
                ushort entry = (ushort)((vram[ntAddr] << 8) | vram[(ntAddr + 1) & 0xFFFF]);
                tileBase = (entry & 0x7FF) << 5;
                hFlip = (entry & 0x0800) != 0;
                vFlip = (entry & 0x1000) != 0;
                palShift = (byte)(((entry >> 13) & 3) << 4);
                prio = (byte)((entry >> 15) & 1);
            }

            int fx = hFlip ? (7 - fineX) : fineX;
            int fy = vFlip ? (7 - fineY) : fineY;
            byte b = vram[(tileBase + (fy << 2) + (fx >> 1)) & 0xFFFF];
            int pxVal = (fx & 1) == 0 ? (b >> 4) : (b & 0xF);

            if (pxVal != 0)
            {
                if (!allowWin || prio >= bgPrio[x])
                {
                    bgColor[x] = (byte)(palShift | pxVal);
                    bgPrio[x] = prio;
                    bgLayer[x] = layerId;
                }
            }
            else if (prio != 0 && sh)
            {
                bgShBright[x] = 1;
            }
        }
    }

    private void RenderSprites(int y, int activeW, int xOffset, bool h40)
    {
        int satBase = (Regs[5] & (h40 ? 0x7E : 0x7F)) << 9;
        int maxSprites = h40 ? 80 : 64;
        // Remove Mega Drive's 20-sprite / 320-pixel per-scanline dropout limit so layered scenes
        // (e.g. Alissa's radio portrait + speech bubble + HUD + active characters) never drop
        // horizontal slices of sprites.
        int maxPerLine = maxSprites;
        int pixelsBudget = activeW * 4;

        int link = 0;
        int onLine = 0;
        bool hadNonZeroX = false;
        var vram = Vram;

        bool interlace2 = (Regs[12] & 6) == 6;

        for (int s = 0; s < maxSprites; s++)
        {
            int off = (satBase + link * 8) & 0xFFFF;
            ushort w0 = (ushort)((vram[off] << 8) | vram[(off + 1) & 0xFFFF]);
            ushort w1 = (ushort)((vram[(off + 2) & 0xFFFF] << 8) | vram[(off + 3) & 0xFFFF]);
            ushort w2 = (ushort)((vram[(off + 4) & 0xFFFF] << 8) | vram[(off + 5) & 0xFFFF]);
            ushort w3 = (ushort)((vram[(off + 6) & 0xFFFF] << 8) | vram[(off + 7) & 0xFFFF]);

            int sy = (w0 & (interlace2 ? 0x3FF : 0x1FF)) - 128;
            int hCells = ((w1 >> 8) & 3) + 1;
            int wCells = ((w1 >> 10) & 3) + 1;
            int nextLink = w1 & 0x7F;
            int height = hCells * 8;

            if (y >= sy && y < sy + height)
            {
                onLine++;
                if (onLine > maxPerLine)
                {
                    SpriteOverflow = true;
                    break;
                }

                int rawX = w3 & 0x1FF;
                if (rawX == 0)
                {
                    if (hadNonZeroX) break;
                }
                else
                {
                    hadNonZeroX = true;
                }

                int logicalX = rawX - 128;
                int sx = logicalX + xOffset;
                int width = wCells * 8;
                int tileBase = w2 & 0x7FF;
                bool hFlip = (w2 & 0x0800) != 0;
                bool vFlip = (w2 & 0x1000) != 0;
                byte palShift = (byte)(((w2 >> 13) & 3) << 4);
                byte prio = (byte)((w2 >> 15) & 1);
                bool isHudSprite = prio == 1 && sy >= 0 && sy < 50 && logicalX >= 220 && logicalX <= 320;

                int row = y - sy;
                if (vFlip) row = height - 1 - row;
                int cellRow = row >> 3;
                int fineY = row & 7;

                for (int px = 0; px < width; px++)
                {
                    if (--pixelsBudget < 0)
                    {
                        SpriteOverflow = true;
                        return;
                    }
                    int screenX = sx + px;
                    if (screenX < 0 || screenX >= activeW) continue;

                    int localX = hFlip ? (width - 1 - px) : px;
                    int cellCol = localX >> 3;
                    int fineX = localX & 7;
                    int tile = (tileBase + cellCol * hCells + cellRow) & 0x7FF;
                    int addr = ((tile << 5) + (fineY << 2) + (fineX >> 1)) & 0xFFFF;
                    byte b = vram[addr];
                    int cIdx = (fineX & 1) == 0 ? (b >> 4) : (b & 0xF);
                    if (cIdx == 0) continue;

                    if (_sprDrawn[screenX] != 0)
                    {
                        SpriteCollision = true;
                    }
                    else
                    {
                        _sprDrawn[screenX] = 1;
                        _sprColor[screenX] = (byte)(palShift | cIdx);
                        _sprPrio[screenX] = prio;
                        _sprIsHud[screenX] = isHudSprite ? (byte)1 : (byte)0;
                    }
                }
            }

            if (nextLink == 0 || nextLink >= maxSprites) break;
            link = nextLink;
        }
    }

    public void SaveState(BinaryWriter w)
    {
        w.Write(Vram);
        for (int i = 0; i < 64; i++) w.Write(Cram[i]);
        for (int i = 0; i < 40; i++) w.Write(Vsram[i]);
        w.Write(Regs);
        w.Write(_code); w.Write(_addr); w.Write(_pending); w.Write(_dmaFillPending); w.Write(_readBuf);
        w.Write(InVBlank); w.Write(InHBlank); w.Write(VIntPending);
        w.Write(SpriteOverflow); w.Write(SpriteCollision); w.Write(OddFrame); w.Write(HIntCounter);
    }

    public void LoadState(BinaryReader r)
    {
        r.Read(Vram, 0, Vram.Length);
        for (int i = 0; i < 64; i++) { Cram[i] = r.ReadUInt16(); UpdateCramColor(i); }
        for (int i = 0; i < 40; i++) Vsram[i] = r.ReadUInt16();
        r.Read(Regs, 0, Regs.Length);
        _code = r.ReadByte(); _addr = r.ReadUInt16(); _pending = r.ReadBoolean();
        _dmaFillPending = r.ReadBoolean(); _readBuf = r.ReadUInt16();
        InVBlank = r.ReadBoolean(); InHBlank = r.ReadBoolean(); VIntPending = r.ReadBoolean();
        SpriteOverflow = r.ReadBoolean(); SpriteCollision = r.ReadBoolean(); OddFrame = r.ReadBoolean();
        HIntCounter = r.ReadInt32();
    }
}
