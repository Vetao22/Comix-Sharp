using System.Runtime.CompilerServices;

namespace ComixRecomp.Core.Cpu;

public sealed partial class M68k
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadReg(int reg, int sz) => sz == 1 ? D[reg] & 0xFFu : sz == 2 ? D[reg] & 0xFFFFu : D[reg];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteReg(int reg, uint val, int sz)
    {
        if (sz == 1) D[reg] = (D[reg] & 0xFFFFFF00u) | (val & 0xFFu);
        else if (sz == 2) D[reg] = (D[reg] & 0xFFFF0000u) | (val & 0xFFFFu);
        else D[reg] = val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadMem(uint addr, int sz) => sz == 1 ? Read8(addr) : sz == 2 ? Read16(addr) : Read32(addr);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteMem(uint addr, uint val, int sz)
    {
        if (sz == 1) Write8(addr, val);
        else if (sz == 2) Write16(addr, val);
        else Write32(addr, val);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint ReadIndexExt(uint baseAddr)
    {
        ushort ext = Fetch16();
        int xreg = (ext >> 12) & 7;
        uint xval = (ext & 0x8000) != 0 ? A[xreg] : D[xreg];
        if ((ext & 0x0800) == 0) xval = (uint)(short)xval;
        int disp = (sbyte)(ext & 0xFF);
        return (uint)(baseAddr + disp + xval);
    }

    /// <summary>Computes the effective address for memory/control EA modes (modes 2..7 except #imm).</summary>
    public uint CalcEa(int mode, int reg, int sz)
    {
        switch (mode)
        {
            case 2: Cycles += 4; return A[reg];
            case 3:
                {
                    Cycles += 4;
                    uint a = A[reg];
                    A[reg] += (uint)(sz == 1 && reg == 7 ? 2 : sz);
                    return a;
                }
            case 4:
                {
                    Cycles += 6;
                    A[reg] -= (uint)(sz == 1 && reg == 7 ? 2 : sz);
                    return A[reg];
                }
            case 5: Cycles += 8; return (uint)(A[reg] + (short)Fetch16());
            case 6: Cycles += 10; return ReadIndexExt(A[reg]);
            case 7:
                switch (reg)
                {
                    case 0: Cycles += 8; return (uint)(short)Fetch16();
                    case 1: Cycles += 12; return Fetch32();
                    case 2: { Cycles += 8; uint b = PC; return (uint)(b + (short)Fetch16()); }
                    case 3: { Cycles += 10; uint b = PC; return ReadIndexExt(b); }
                    default: return 0;
                }
            default: return 0;
        }
    }

    /// <summary>Computes EA for control modes (LEA, PEA, JMP, JSR, MOVEM control).</summary>
    public uint CalcControlEa(int mode, int reg)
    {
        switch (mode)
        {
            case 2: return A[reg];
            case 5: Cycles += 4; return (uint)(A[reg] + (short)Fetch16());
            case 6: Cycles += 6; return ReadIndexExt(A[reg]);
            case 7:
                switch (reg)
                {
                    case 0: Cycles += 4; return (uint)(short)Fetch16();
                    case 1: Cycles += 8; return Fetch32();
                    case 2: { Cycles += 4; uint b = PC; return (uint)(b + (short)Fetch16()); }
                    case 3: { Cycles += 6; uint b = PC; return ReadIndexExt(b); }
                    default: return 0;
                }
            default: return 0;
        }
    }

    public uint ReadEa(int mode, int reg, int sz)
    {
        if (mode == 0) return ReadReg(reg, sz);
        if (mode == 1) return sz == 1 ? A[reg] & 0xFFu : sz == 2 ? A[reg] & 0xFFFFu : A[reg];
        if (mode == 7 && reg == 4)
        {
            if (sz == 1) { Cycles += 4; return Fetch16() & 0xFFu; }
            if (sz == 2) { Cycles += 4; return Fetch16(); }
            Cycles += 8; return Fetch32();
        }
        uint ea = CalcEa(mode, reg, sz);
        if (sz == 4) Cycles += 4;
        return ReadMem(ea, sz);
    }

    public void WriteEa(int mode, int reg, int sz, uint val)
    {
        if (mode == 0) { WriteReg(reg, val, sz); return; }
        if (mode == 1) { A[reg] = sz == 2 ? (uint)(short)val : val; return; }
        uint ea = CalcEa(mode, reg, sz);
        if (sz == 4) Cycles += 4;
        WriteMem(ea, val, sz);
    }

    /// <summary>Reads an operand from EA and keeps its address for write-back (RMW).</summary>
    public uint ReadEaRmw(int mode, int reg, int sz, out uint ea)
    {
        if (mode == 0) { ea = 0; return ReadReg(reg, sz); }
        ea = CalcEa(mode, reg, sz);
        if (sz == 4) Cycles += 4;
        return ReadMem(ea, sz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteEaRmw(int mode, int reg, int sz, uint ea, uint val)
    {
        if (mode == 0) WriteReg(reg, val, sz);
        else WriteMem(ea, val, sz);
    }
}
