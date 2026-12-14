using System.Runtime.CompilerServices;

namespace ComixRecomp.Core.Cpu;

/// <summary>Bus used by the 68000 for everything outside the ROM/RAM fast paths.</summary>
public interface IM68kBus
{
    byte ReadByte(uint address);
    ushort ReadWord(uint address);
    void WriteByte(uint address, byte value);
    void WriteWord(uint address, ushort value);
    /// <summary>Called when the CPU accepts an interrupt; returns nothing (autovectored).</summary>
    void AcknowledgeInterrupt(int level);
}

/// <summary>
/// Motorola 68000 core. Shared by the interpreter (fallback) and the statically recompiled code,
/// which manipulates these same fields directly.
/// </summary>
public sealed partial class M68k
{
    // ---- Architectural state -------------------------------------------------------------------
    public readonly uint[] D = new uint[8];
    public readonly uint[] A = new uint[8];   // A[7] is the *active* stack pointer
    public uint PC;
    public uint InactiveSp;                    // USP when in supervisor mode, SSP when in user mode
    public bool X, N, Z, V, C;
    public bool S = true, T;
    public int IntMask = 7;
    public bool Stopped;

    // ---- Timing / interrupts --------------------------------------------------------------------
    /// <summary>Cycles consumed in the current time slice (incremented by both interpreter and recompiled code).</summary>
    public int Cycles;
    /// <summary>Highest pending interrupt level (0 = none). Set by the VDP.</summary>
    public int PendingIrq;
    public long TotalInstructions;

    // ---- Memory ---------------------------------------------------------------------------------
    public readonly byte[] Rom;
    public readonly byte[] Ram = new byte[0x10000];
    private readonly uint _romMask;
    public IM68kBus Bus;

    /// <summary>Raised for diagnostic events (line-F asserts, illegal opcodes, ...).</summary>
    public Action<string>? Log;

    public M68k(byte[] rom, IM68kBus bus)
    {
        Rom = rom;
        _romMask = (uint)rom.Length - 1;
        Bus = bus;
    }

    // ---- Status register ------------------------------------------------------------------------
    public ushort CCR
    {
        get => (ushort)((X ? 0x10 : 0) | (N ? 8 : 0) | (Z ? 4 : 0) | (V ? 2 : 0) | (C ? 1 : 0));
        set { X = (value & 0x10) != 0; N = (value & 8) != 0; Z = (value & 4) != 0; V = (value & 2) != 0; C = (value & 1) != 0; }
    }

    public ushort SR
    {
        get => (ushort)((T ? 0x8000 : 0) | (S ? 0x2000 : 0) | (IntMask << 8) | CCR);
        set
        {
            CCR = (ushort)(value & 0x1F);
            T = (value & 0x8000) != 0;
            IntMask = (value >> 8) & 7;
            bool ns = (value & 0x2000) != 0;
            if (ns != S)
            {
                (A[7], InactiveSp) = (InactiveSp, A[7]);
                S = ns;
            }
        }
    }

    public uint USP
    {
        get => S ? InactiveSp : A[7];
        set { if (S) InactiveSp = value; else A[7] = value; }
    }

    public uint SSP
    {
        get => S ? A[7] : InactiveSp;
        set { if (S) A[7] = value; else InactiveSp = value; }
    }

    // ---- Memory access (fast paths for ROM and work RAM) ---------------------------------------
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Read8(uint a)
    {
        a &= 0xFFFFFF;
        if (a < 0x400000) return a <= _romMask ? Rom[a] : (byte)0;
        if (a >= 0xE00000) return Ram[a & 0xFFFF];
        return Bus.ReadByte(a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort Read16(uint a)
    {
        a &= 0xFFFFFE;
        if (a < 0x400000) return a <= _romMask ? (ushort)(Rom[a] << 8 | Rom[a + 1]) : (ushort)0;
        if (a >= 0xE00000) { a &= 0xFFFF; return (ushort)(Ram[a] << 8 | Ram[a + 1]); }
        return Bus.ReadWord(a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Read32(uint a) => (uint)Read16(a) << 16 | Read16(a + 2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write8(uint a, uint v)
    {
        a &= 0xFFFFFF;
        if (a >= 0xE00000) { Ram[a & 0xFFFF] = (byte)v; return; }
        if (a < 0x400000) return;
        Bus.WriteByte(a, (byte)v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write16(uint a, uint v)
    {
        a &= 0xFFFFFE;
        if (a >= 0xE00000) { a &= 0xFFFF; Ram[a] = (byte)(v >> 8); Ram[a + 1] = (byte)v; return; }
        if (a < 0x400000) return;
        Bus.WriteWord(a, (ushort)v);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write32(uint a, uint v) { Write16(a, v >> 16); Write16(a + 2, v); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort Fetch16() { ushort w = Read16(PC); PC += 2; return w; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Fetch32() { uint l = Read32(PC); PC += 4; return l; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push32(uint v) { A[7] -= 4; Write32(A[7], v); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push16(uint v) { A[7] -= 2; Write16(A[7], v); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Pop32() { uint v = Read32(A[7]); A[7] += 4; return v; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort Pop16() { ushort v = Read16(A[7]); A[7] += 2; return v; }

    // ---- Reset / exceptions / interrupts --------------------------------------------------------
    public void Reset()
    {
        Array.Clear(D); Array.Clear(A);
        S = true; T = false; IntMask = 7; Stopped = false;
        X = N = Z = V = C = false;
        InactiveSp = 0;
        A[7] = Read32(0);
        PC = Read32(4);
        PendingIrq = 0;
    }

    /// <summary>Standard group 1/2 exception: push PC and SR on the supervisor stack and jump through the vector.</summary>
    public void Exception(int vector, uint returnPc)
    {
        ushort oldSr = SR;
        if (!S) { (A[7], InactiveSp) = (InactiveSp, A[7]); S = true; }
        T = false;
        Push32(returnPc);
        Push16(oldSr);
        PC = Read32((uint)vector * 4);
        Cycles += 34;
    }

    /// <summary>Accepts the pending interrupt if its level is above the mask. Returns true if taken.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool CheckInterrupts()
    {
        int lvl = PendingIrq;
        if (lvl == 0 || (lvl <= IntMask && lvl != 7)) return false;
        TakeInterrupt(lvl);
        return true;
    }

    private void TakeInterrupt(int lvl)
    {
        Stopped = false;
        Bus.AcknowledgeInterrupt(lvl);
        Exception(24 + lvl, PC);
        IntMask = lvl;
        Cycles += 10;
    }

    // ---- Save state -----------------------------------------------------------------------------
    public void SaveState(BinaryWriter w)
    {
        foreach (var r in D) w.Write(r);
        foreach (var r in A) w.Write(r);
        w.Write(PC); w.Write(InactiveSp); w.Write(SR); w.Write(Stopped);
        w.Write(PendingIrq); w.Write(TotalInstructions);
        w.Write(Ram);
    }

    public void LoadState(BinaryReader r)
    {
        for (int i = 0; i < 8; i++) D[i] = r.ReadUInt32();
        for (int i = 0; i < 8; i++) A[i] = r.ReadUInt32();
        PC = r.ReadUInt32();
        uint inactive = r.ReadUInt32();
        ushort sr = r.ReadUInt16();
        // Set SR raw without swapping stacks: restore S then CCR/mask directly.
        S = (sr & 0x2000) != 0; T = (sr & 0x8000) != 0; IntMask = (sr >> 8) & 7; CCR = (ushort)(sr & 0x1F);
        InactiveSp = inactive;
        Stopped = r.ReadBoolean();
        PendingIrq = r.ReadInt32();
        TotalInstructions = r.ReadInt64();
        r.Read(Ram, 0, Ram.Length);
    }
}
