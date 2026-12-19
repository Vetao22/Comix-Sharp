namespace ComixRecomp.Sound;

/// <summary>
/// Coordinates the Z80 sound CPU, YM2612 FM+DAC chip, SN76489 PSG, resampler, and enhancer.
/// </summary>
public sealed class SoundSystem : IZ80Bus
{
    public const double MasterClock = 53693175.0;
    public const double Z80Clock = MasterClock / 15.0; // 3,579,545 Hz
    public const int Z80CyclesPerYmSample = 67; // ~3,579,545 / 53,267.04 ≈ 67.20
    private const int RingCapacity = 32768; // stereo floats (must be power of 2)
    private const int RingMask = RingCapacity - 1;

    private readonly byte[] _rom68k;
    private readonly uint _romMask;
    private readonly Z80 _z80;
    private readonly Ym2612 _ym = new();
    private readonly Sn76489 _psg = new();
    private readonly Resampler _resampler;
    private readonly Enhancer _enhancer;

    private readonly float[] _ring = new float[RingCapacity];
    private int _ringWrite, _ringRead, _ringCount;

    private uint _bank;       // 9-bit bank register (bits 15..23 of 68k addr)
    private bool _z80Reset = true;
    private bool _busReq;

    private double _ymAcc;
    private int _psgLatch;

    public byte[] Z80Ram { get; } = new byte[0x2000];
    public SoundEnhancements Enhancements { get; } = new();
    public bool BusGranted => _busReq;
    public int AvailableSamples => _ringCount / 2;

    public SoundSystem(byte[] rom68k, int outputRate = 48000)
    {
        _rom68k = rom68k;
        _romMask = (uint)Math.Max(0, rom68k.Length - 1);
        _z80 = new Z80(this);
        _resampler = new Resampler(Ym2612.NativeSampleRate, outputRate);
        _enhancer = new Enhancer(outputRate);
        Reset();
    }

    public void Reset()
    {
        Array.Clear(Z80Ram);
        _z80.Reset();
        _ym.Reset();
        _psg.Reset();
        _resampler.Reset();
        _enhancer.Reset();
        _bank = 0;
        _z80Reset = true;
        _busReq = false;
        _ymAcc = 0;
        _psgLatch = 0;
        _ringWrite = _ringRead = _ringCount = 0;
    }

    // ---- 68k interface -------------------------------------------------------------------------
    public void WriteBusRequest(bool request) => _busReq = request;

    public void WriteReset(bool resetAsserted)
    {
        if (resetAsserted && !_z80Reset)
        {
            _z80.Reset();
            _ym.Reset();
            _bank = 0;
        }
        else if (!resetAsserted && _z80Reset)
        {
            _z80.Reset();
        }
        _z80Reset = resetAsserted;
    }

    public byte Read68k(uint address)
    {
        if (!_busReq) return 0xFF;
        ushort za = (ushort)(address & 0xFFFF);
        if (za < 0x4000) return Z80Ram[za & 0x1FFF];
        if (za < 0x6000) return _ym.ReadStatus();
        return 0xFF;
    }

    public void Write68k(uint address, byte value)
    {
        if (!_busReq) return;
        ushort za = (ushort)(address & 0xFFFF);
        if (za < 0x4000) { Z80Ram[za & 0x1FFF] = value; return; }
        if (za < 0x6000) { _ym.WritePort(za & 3, value); return; }
        if (za == 0x6000) { _bank = (_bank >> 1) | ((uint)(value & 1) << 8); return; }
        if (za >= 0x7F00 && za <= 0x7FFF && (za & 0x1F) == 0x11) { _psg.Write(value); }
    }

    public void WritePsg(byte value) => _psg.Write(value);

    public void SetZ80Interrupt(bool asserted) => _z80.SetInt(asserted);

    // ---- Z80 bus -------------------------------------------------------------------------------
    byte IZ80Bus.Read(ushort addr)
    {
        if (addr < 0x4000) return Z80Ram[addr & 0x1FFF];
        if (addr < 0x6000) return _ym.ReadStatus();
        if (addr < 0x8000) return 0xFF;
        uint romAddr = (_bank << 15) | (uint)(addr & 0x7FFF);
        return romAddr < _rom68k.Length ? _rom68k[romAddr & _romMask] : (byte)0xFF;
    }

    void IZ80Bus.Write(ushort addr, byte val)
    {
        if (addr < 0x4000) { Z80Ram[addr & 0x1FFF] = val; return; }
        if (addr < 0x6000) { _ym.WritePort(addr & 3, val); return; }
        if (addr >= 0x6000 && addr < 0x6100) { _bank = (_bank >> 1) | ((uint)(val & 1) << 8); return; }
        if (addr >= 0x7F00 && addr <= 0x7FFF && (addr & 0x1F) == 0x11) { _psg.Write(val); }
    }

    byte IZ80Bus.In(ushort port) => 0xFF;
    void IZ80Bus.Out(ushort port, byte val) { }

    // ---- Emulation step ------------------------------------------------------------------------
    private const double Z80PerYm = Z80Clock / Ym2612.NativeSampleRate; // 67.2 exact
    private const double PsgTicksPerYm = Z80PerYm / 16.0;               // 4.2 exact

    public void RunCycles(int z80Cycles)
    {
        int remaining = z80Cycles;
        while (remaining > 0)
        {
            int step = (!_z80Reset && !_busReq) ? _z80.Step() : Math.Min(remaining, 16);
            remaining -= step;

            _ymAcc += step;
            while (_ymAcc >= Z80PerYm)
            {
                _ymAcc -= Z80PerYm;
                _psgLatch = _psg.StepSample(PsgTicksPerYm);
                _ym.StepSample(out int fmL, out int fmR);
                float fl = (fmL * Enhancements.FmVolume + _psgLatch * Enhancements.PsgVolume) / 14336f;
                float fr = (fmR * Enhancements.FmVolume + _psgLatch * Enhancements.PsgVolume) / 14336f;
                _resampler.PushNativeSample(fl, fr, Enhancements.Remastered, _ring, ref _ringWrite, RingMask, ref _ringCount);
            }
        }
    }

    /// <summary>Drops oldest buffered samples if queued audio exceeds maxFrames.</summary>
    public void TrimBuffer(int maxFrames)
    {
        int avail = _ringCount / 2;
        if (avail <= maxFrames) return;
        int drop = (avail - maxFrames) * 2;
        _ringRead = (_ringRead + drop) & RingMask;
        _ringCount -= drop;
    }

    public int ReadSamples(Span<float> interleavedStereo)
    {
        int availFrames = _ringCount / 2;
        int wantFrames = Math.Min(availFrames, interleavedStereo.Length / 2);
        for (int i = 0; i < wantFrames; i++)
        {
            float l = _ring[_ringRead & RingMask];
            float r = _ring[(_ringRead + 1) & RingMask];
            _ringRead = (_ringRead + 2) & RingMask;
            _ringCount -= 2;
            _enhancer.ProcessSample(ref l, ref r, Enhancements);
            interleavedStereo[i * 2] = l;
            interleavedStereo[i * 2 + 1] = r;
        }
        return wantFrames;
    }

    public void SaveState(BinaryWriter w)
    {
        w.Write(3); // version (3: fractional double PSG counters)
        w.Write(_bank);
        w.Write(_z80Reset);
        w.Write(_busReq);
        w.Write(_ymAcc);
        w.Write(_psgLatch);
        w.Write(Z80Ram);
        _z80.SaveState(w);
        _ym.SaveState(w);
        _psg.SaveState(w);
    }

    public void LoadState(BinaryReader r)
    {
        int ver = r.ReadInt32();
        if (ver != 2 && ver != 3) throw new InvalidDataException($"Unsupported sound state version {ver}");
        _bank = r.ReadUInt32();
        _z80Reset = r.ReadBoolean();
        _busReq = r.ReadBoolean();
        _ymAcc = r.ReadDouble();
        _psgLatch = r.ReadInt32();
        r.Read(Z80Ram, 0, Z80Ram.Length);
        _z80.LoadState(r);
        _ym.LoadState(r);
        _psg.LoadState(r, ver);
        _resampler.Reset();
        _enhancer.Reset();
        _ringWrite = _ringRead = _ringCount = 0;
    }
}
