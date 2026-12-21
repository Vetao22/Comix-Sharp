using System.Text;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.Cpu;
using ComixRecomp.Core.Input;
using ComixRecomp.Core.Video;
using ComixRecomp.Sound;

namespace ComixRecomp.Core;

/// <summary>
/// Full Mega Drive / Genesis machine hosting Comix Zone, capable of running either
/// the statically recompiled native assembly (with interpreter fallback for RAM code)
/// or pure interpreter mode.
/// </summary>
public sealed class GenesisMachine
{
    public const int ScanlinesPerFrame = 262;
    public const int ActiveScanlines = 224;
    public const int CyclesPerLine68k = 488;
    public const int ActiveCycles68k = 390;
    public const int HBlankCycles68k = CyclesPerLine68k - ActiveCycles68k;
    public const int ActiveCyclesZ80 = 182;
    public const int HBlankCyclesZ80 = 46;

    public readonly M68k Cpu;
    public readonly Vdp Vdp;
    public readonly Joypad Joypad;
    public readonly SoundSystem Sound;
    public readonly GenesisBus Bus;
    public readonly Cheats.CheatEngine Cheats = new();

    /// <summary>Optional statically recompiled runner: returns true if compiled code handled current PC.</summary>
    public Func<M68k, int, bool>? RecompiledRunner { get; set; }

    public long FrameCount { get; private set; }
    public long RecompiledSlices { get; private set; }
    public long InterpreterSteps { get; private set; }

    public int FrameWidth => Vdp.ViewportWidth;
    public uint[] CurrentFramebuffer => Vdp.Framebuffer;
    public uint[] PreviousFramebuffer { get; private set; } = new uint[Vdp.ScreenWidth * Vdp.ScreenHeight];

    public void SetAspectMode(AspectMode mode)
    {
        int vpWidth = mode switch
        {
            AspectMode.Widescreen16x10 => 360,
            AspectMode.Widescreen16x9 => 400,
            AspectMode.Ultrawide21x9 => Vdp.MaxViewportWidth,
            AspectMode.SuperUltrawide32x9 => Vdp.MaxViewportWidth,
            _ => Vdp.ScreenWidth,
        };
        Vdp.SetViewportWidth(vpWidth);
        if (PreviousFramebuffer.Length != Vdp.Framebuffer.Length)
            PreviousFramebuffer = new uint[Vdp.Framebuffer.Length];
    }

    private bool _hIntPending;
    private bool _vIntPending;
    private int _cycleTarget;

    public GenesisMachine(byte[] rom, int audioOutputRate = 48000, Func<M68k, int, bool>? recompiledRunner = null)
    {
        byte[] patchedRom = Rom.WidescreenRomPatcher.CreatePatchedCopy(rom);
        Vdp = new Vdp();
        Joypad = new Joypad();
        Sound = new SoundSystem(patchedRom, audioOutputRate);
        Bus = new GenesisBus(Vdp, Joypad, Sound);
        Cpu = new M68k(patchedRom, Bus);
        RecompiledRunner = recompiledRunner;

        Vdp.Read68kWord = addr => Cpu.Read16(addr);
        Vdp.OnVIntChanged = () =>
        {
            if (Vdp.VIntPending && Vdp.VIntEnabled)
            {
                _vIntPending = true;
                UpdateCpuIrq();
            }
        };
        Bus.OnInterruptAck = level =>
        {
            if (level == 6) { _vIntPending = false; Vdp.VIntPending = false; }
            else if (level == 4) { _hIntPending = false; }
            UpdateCpuIrq();
        };

        Reset();
    }

    public void Reset()
    {
        Vdp.Reset();
        Joypad.Reset();
        Sound.Reset();
        Cpu.Reset();
        Array.Clear(PreviousFramebuffer);
        _hIntPending = false;
        _vIntPending = false;
        _cycleTarget = 0;
        Cpu.Cycles = 0;
        FrameCount = 0;
        RecompiledSlices = 0;
        InterpreterSteps = 0;
    }

    private void UpdateCpuIrq()
    {
        if (_vIntPending && Vdp.VIntEnabled) Cpu.PendingIrq = 6;
        else if (_hIntPending && Vdp.HIntEnabled) Cpu.PendingIrq = 4;
        else Cpu.PendingIrq = 0;
    }

    public void RunFrame()
    {
        Cheats.Apply(Cpu);
        if (PreviousFramebuffer.Length != Vdp.Framebuffer.Length)
            PreviousFramebuffer = new uint[Vdp.Framebuffer.Length];
        Array.Copy(Vdp.Framebuffer, PreviousFramebuffer, Vdp.Framebuffer.Length);
        int hp = (Cpu.Ram[0xBF04] << 8) | Cpu.Ram[0xBF05];
        Vdp.AllowWidescreenExpand = hp > 0 && hp <= 0x0600;
        Vdp.InVBlank = false;
        Vdp.OddFrame = (FrameCount & 1) != 0;
        Vdp.HIntCounter = Vdp.Regs[10];

        for (int line = 0; line < ScanlinesPerFrame; line++)
        {
            Bus.CurrentScanline = line;

            if (line == ActiveScanlines)
            {
                Vdp.InVBlank = true;
                Vdp.VIntPending = true;
                _vIntPending = true;
                UpdateCpuIrq();
                Sound.SetZ80Interrupt(true);
            }
            else if (line == ActiveScanlines + 1)
            {
                Sound.SetZ80Interrupt(false);
            }

            Vdp.InHBlank = false;
            Bus.CycleInLine = 0;
            Run68kSlice(ActiveCycles68k);
            Sound.RunCycles(ActiveCyclesZ80);

            if (line < ActiveScanlines)
            {
                Vdp.RenderScanline(line);
                if (--Vdp.HIntCounter < 0)
                {
                    Vdp.HIntCounter = Vdp.Regs[10];
                    if (Vdp.HIntEnabled)
                    {
                        _hIntPending = true;
                        UpdateCpuIrq();
                    }
                }
            }
            else
            {
                Vdp.HIntCounter = Vdp.Regs[10];
            }

            Vdp.InHBlank = true;
            Bus.CycleInLine = ActiveCycles68k;
            Run68kSlice(HBlankCycles68k);
            Sound.RunCycles(HBlankCyclesZ80);

            Joypad.TickScanline();
        }

        Cheats.Apply(Cpu);
        FrameCount++;
    }

    private void Run68kSlice(int budget)
    {
        _cycleTarget += budget;
        var runner = RecompiledRunner;
        while (Cpu.Cycles < _cycleTarget)
        {
            if (Cpu.CheckInterrupts())
                continue;

            if (runner != null && !Cpu.Stopped && runner(Cpu, _cycleTarget))
            {
                RecompiledSlices++;
                continue;
            }

            Cpu.Step();
            InterpreterSteps++;
        }
        if (Cpu.Cycles > 1_000_000)
        {
            Cpu.Cycles -= 1_000_000;
            _cycleTarget -= 1_000_000;
        }
    }

    public void SaveState(Stream stream)
    {
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        w.Write("CZRS"u8);
        w.Write(SaveStates.SaveStateManager.FormatVersion);
        w.Write(FrameCount);
        w.Write(_hIntPending);
        w.Write(_vIntPending);
        w.Write(Cpu.Cycles);
        w.Write(_cycleTarget);
        Cpu.SaveState(w);
        Vdp.SaveState(w);
        Joypad.SaveState(w);
        Sound.SaveState(w);
    }

    public void LoadState(Stream stream)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = r.ReadBytes(4);
        if (magic.Length != 4 || magic[0] != 'C' || magic[1] != 'Z' || magic[2] != 'R' || magic[3] != 'S')
            throw new InvalidDataException("Invalid save state file.");
        int ver = r.ReadInt32();
        if (ver != SaveStates.SaveStateManager.FormatVersion)
            throw new InvalidDataException($"Incompatible save state version ({ver}).");
        FrameCount = r.ReadInt64();
        _hIntPending = r.ReadBoolean();
        _vIntPending = r.ReadBoolean();
        Cpu.Cycles = r.ReadInt32();
        _cycleTarget = r.ReadInt32();
        Cpu.LoadState(r);
        Vdp.LoadState(r);
        Joypad.LoadState(r);
        Sound.LoadState(r);
        UpdateCpuIrq();
        if (PreviousFramebuffer.Length != Vdp.Framebuffer.Length)
            PreviousFramebuffer = new uint[Vdp.Framebuffer.Length];
        Array.Copy(Vdp.Framebuffer, PreviousFramebuffer, Vdp.Framebuffer.Length);
    }
}
