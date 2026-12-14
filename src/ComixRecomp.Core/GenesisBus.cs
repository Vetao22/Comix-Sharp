using ComixRecomp.Core.Cpu;
using ComixRecomp.Core.Input;
using ComixRecomp.Core.Video;
using ComixRecomp.Sound;

namespace ComixRecomp.Core;

/// <summary>Sega Mega Drive / Genesis 68000 memory-mapped I/O bus.</summary>
public sealed class GenesisBus : IM68kBus
{
    public readonly Vdp Vdp;
    public readonly Joypad Joypad;
    public readonly SoundSystem Sound;
    public int CurrentScanline { get; set; }
    public int CycleInLine { get; set; }

    /// <summary>Callback raised when the 68k acknowledges an interrupt level (4=HBlank, 6=VBlank).</summary>
    public Action<int>? OnInterruptAck;

    public GenesisBus(Vdp vdp, Joypad joypad, SoundSystem sound)
    {
        Vdp = vdp;
        Joypad = joypad;
        Sound = sound;
    }

    public byte ReadByte(uint address)
    {
        address &= 0xFFFFFF;

        if (address >= 0xA00000 && address <= 0xA0FFFF)
            return Sound.Read68k(address);

        if (address >= 0xA10000 && address <= 0xA1001F)
        {
            uint reg = address & 0x1E;
            return reg switch
            {
                0x00 => 0xA0, // USA (bit 7), NTSC (bit 6 = 0), No Sega CD (bit 5 = 1)
                0x02 => Joypad.ReadData(0),
                0x04 => Joypad.ReadData(1),
                0x06 => Joypad.ReadData(2),
                0x08 => Joypad.ReadCtrl(0),
                0x0A => Joypad.ReadCtrl(1),
                0x0C => Joypad.ReadCtrl(2),
                _ => 0xFF,
            };
        }

        if (address == 0xA11100) return (byte)(Sound.BusGranted ? 0x00 : 0x01);
        if (address == 0xA11101) return 0x00;

        if (address >= 0xC00000 && address <= 0xDFFFFF && (address & 0xE700E0) == 0xC00000)
        {
            ushort w = ReadVdpWord(address & 0x1E);
            return (address & 1) == 0 ? (byte)(w >> 8) : (byte)w;
        }

        return 0xFF;
    }

    public ushort ReadWord(uint address)
    {
        address &= 0xFFFFFE;

        if (address >= 0xA00000 && address <= 0xA0FFFF)
        {
            byte b = Sound.Read68k(address);
            return (ushort)((b << 8) | b);
        }

        if (address >= 0xA10000 && address <= 0xA1001F)
        {
            byte lo = ReadByte(address + 1);
            return (ushort)((lo << 8) | lo);
        }

        if (address == 0xA11100)
            return (ushort)(Sound.BusGranted ? 0x0000 : 0x0100);

        if (address >= 0xC00000 && address <= 0xDFFFFF && (address & 0xE700E0) == 0xC00000)
            return ReadVdpWord(address & 0x1E);

        return 0xFFFF;
    }

    public void WriteByte(uint address, byte value)
    {
        address &= 0xFFFFFF;

        if (address >= 0xA00000 && address <= 0xA0FFFF)
        {
            Sound.Write68k(address, value);
            return;
        }

        if (address >= 0xA10000 && address <= 0xA1001F)
        {
            switch (address & 0x1E)
            {
                case 0x02: Joypad.WriteData(0, value); break;
                case 0x04: Joypad.WriteData(1, value); break;
                case 0x06: Joypad.WriteData(2, value); break;
                case 0x08: Joypad.WriteCtrl(0, value); break;
                case 0x0A: Joypad.WriteCtrl(1, value); break;
                case 0x0C: Joypad.WriteCtrl(2, value); break;
            }
            return;
        }

        if (address == 0xA11100) { Sound.WriteBusRequest((value & 1) != 0); return; }
        if (address == 0xA11200) { Sound.WriteReset((value & 1) == 0); return; }
        if (address >= 0xA14000 && address <= 0xA14003) return;

        if (address >= 0xC00000 && address <= 0xDFFFFF && (address & 0xE700E0) == 0xC00000)
        {
            uint reg = address & 0x1F;
            if ((reg & 0x19) == 0x11) { Sound.WritePsg(value); return; }
            WriteVdpWord(reg & 0x1E, (ushort)((value << 8) | value));
        }
    }

    public void WriteWord(uint address, ushort value)
    {
        address &= 0xFFFFFE;

        if (address >= 0xA00000 && address <= 0xA0FFFF)
        {
            Sound.Write68k(address, (byte)(value >> 8));
            return;
        }

        if (address >= 0xA10000 && address <= 0xA1001F)
        {
            WriteByte(address + 1, (byte)value);
            return;
        }

        if (address == 0xA11100) { Sound.WriteBusRequest((value & 0x0100) != 0); return; }
        if (address == 0xA11200) { Sound.WriteReset((value & 0x0100) == 0); return; }
        if (address >= 0xA14000 && address <= 0xA14003) return;

        if (address >= 0xC00000 && address <= 0xDFFFFF && (address & 0xE700E0) == 0xC00000)
        {
            uint reg = address & 0x1E;
            if (reg >= 0x10 && reg <= 0x17) { Sound.WritePsg((byte)value); return; }
            WriteVdpWord(reg, value);
        }
    }

    private ushort ReadVdpWord(uint reg) => reg switch
    {
        0x00 or 0x02 => Vdp.ReadData(),
        0x04 or 0x06 => Vdp.ReadControl(),
        >= 0x08 and <= 0x0E => Vdp.ReadHvCounter(CurrentScanline, CycleInLine),
        _ => 0,
    };

    private void WriteVdpWord(uint reg, ushort val)
    {
        switch (reg)
        {
            case 0x00:
            case 0x02:
                Vdp.WriteData(val);
                break;
            case 0x04:
            case 0x06:
                Vdp.WriteControl(val);
                break;
        }
    }

    public void AcknowledgeInterrupt(int level) => OnInterruptAck?.Invoke(level);
}
