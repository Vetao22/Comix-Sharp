using System.Text;

namespace ComixRecomp.Core.Cpu;

public sealed partial class M68k
{
    /// <summary>Fallback entry point called by recompiled code for any uncommon instruction.</summary>
    public void StepAt(uint pc)
    {
        PC = pc;
        Step();
    }

    /// <summary>Executes one 68000 instruction and returns cycles consumed.</summary>
    public int Step()
    {
        int startCycles = Cycles;
        if (Stopped)
        {
            Cycles += 4;
            return 4;
        }

        TotalInstructions++;
        uint insnPc = PC;
        ushort op = Fetch16();
        int top = op >> 12;

        switch (top)
        {
            case 0x0: ExecGroup0(op, insnPc); break;
            case 0x1: ExecMove(op, 1); break;
            case 0x2: ExecMove(op, 4); break;
            case 0x3: ExecMove(op, 2); break;
            case 0x4: ExecGroup4(op, insnPc); break;
            case 0x5: ExecGroup5(op); break;
            case 0x6: ExecGroup6(op); break;
            case 0x7: // MOVEQ
                {
                    int rx = (op >> 9) & 7;
                    uint v = (uint)(sbyte)(op & 0xFF);
                    D[rx] = v;
                    Logic32(v);
                    Cycles += 4;
                    break;
                }
            case 0x8: ExecGroup8(op, insnPc); break;
            case 0x9: ExecSubGroup(op); break;
            case 0xA: Exception(10, insnPc); break;
            case 0xB: ExecCmpEorGroup(op); break;
            case 0xC: ExecGroupC(op); break;
            case 0xD: ExecAddGroup(op); break;
            case 0xE: ExecShiftGroup(op); break;
            case 0xF: ExecLineF(op, insnPc); break;
        }

        return Cycles - startCycles;
    }

    private static int DecodeSize(int bits) => bits switch { 0 => 1, 1 => 2, _ => 4 };

    private void ExecGroup0(ushort op, uint insnPc)
    {
        int mode = (op >> 3) & 7;
        int reg = op & 7;

        // Dynamic bit ops (bit 8 == 1) and MOVEP
        if ((op & 0x0100) != 0)
        {
            if (mode == 1) // MOVEP
            {
                int dx = (op >> 9) & 7;
                int opm = (op >> 6) & 7;
                uint addr = (uint)(A[reg] + (short)Fetch16());
                if (opm == 4) // word mem -> reg
                {
                    ushort w = (ushort)(Read8(addr) << 8 | Read8(addr + 2));
                    WriteReg(dx, w, 2);
                    Cycles += 16;
                }
                else if (opm == 5) // long mem -> reg
                {
                    uint l = (uint)Read8(addr) << 24 | (uint)Read8(addr + 2) << 16 | (uint)Read8(addr + 4) << 8 | Read8(addr + 6);
                    D[dx] = l;
                    Cycles += 24;
                }
                else if (opm == 6) // word reg -> mem
                {
                    Write8(addr, D[dx] >> 8);
                    Write8(addr + 2, D[dx]);
                    Cycles += 16;
                }
                else if (opm == 7) // long reg -> mem
                {
                    Write8(addr, D[dx] >> 24);
                    Write8(addr + 2, D[dx] >> 16);
                    Write8(addr + 4, D[dx] >> 8);
                    Write8(addr + 6, D[dx]);
                    Cycles += 24;
                }
                else Exception(4, insnPc);
                return;
            }

            int bitNum = (int)D[(op >> 9) & 7];
            ExecBitOp((op >> 6) & 3, mode, reg, bitNum);
            return;
        }

        // Immediate ALU: ORI(0), ANDI(1), SUBI(2), ADDI(3), EORI(5), CMPI(6)
        int hi = (op >> 9) & 7;
        if (hi == 4) // Static bit ops: 08xx
        {
            int bitNum = Fetch16() & 0xFF;
            ExecBitOp((op >> 6) & 3, mode, reg, bitNum);
            return;
        }
        if (hi == 7) { Exception(4, insnPc); return; }
        int szBits = (op >> 6) & 3;
        if (szBits == 3) { Exception(4, insnPc); return; }
        int sz = DecodeSize(szBits);

        // ORI/ANDI/EORI to CCR or SR
        if (mode == 7 && reg == 4 && (hi == 0 || hi == 1 || hi == 5))
        {
            ushort imm = Fetch16();
            if (sz == 1)
            {
                ushort c = CCR;
                c = hi switch { 0 => (ushort)(c | imm), 1 => (ushort)(c & imm), _ => (ushort)(c ^ imm) };
                CCR = (ushort)(c & 0x1F);
                Cycles += 20;
            }
            else if (sz == 2)
            {
                if (!S) { Exception(8, insnPc); return; }
                ushort s = SR;
                s = hi switch { 0 => (ushort)(s | imm), 1 => (ushort)(s & imm), _ => (ushort)(s ^ imm) };
                SR = (ushort)(s & 0xA71F);
                Cycles += 20;
            }
            else Exception(4, insnPc);
            return;
        }

        uint immVal = sz == 4 ? Fetch32() : (sz == 1 ? (uint)(Fetch16() & 0xFF) : Fetch16());
        Cycles += (sz == 4 ? 8 : 4);

        if (hi == 6) // CMPI
        {
            uint dst = ReadEa(mode, reg, sz);
            Cmp(immVal, dst, sz);
            return;
        }

        uint val = ReadEaRmw(mode, reg, sz, out uint ea);
        uint res = hi switch
        {
            0 => OrOp(immVal, val, sz),
            1 => AndOp(immVal, val, sz),
            2 => Sub(immVal, val, sz),
            3 => Add(immVal, val, sz),
            5 => EorOp(immVal, val, sz),
            _ => val,
        };
        WriteEaRmw(mode, reg, sz, ea, res);
    }

    private uint OrOp(uint a, uint b, int sz) { uint r = (a | b) & Mask(sz); Logic(r, sz); return r; }
    private uint AndOp(uint a, uint b, int sz) { uint r = (a & b) & Mask(sz); Logic(r, sz); return r; }
    private uint EorOp(uint a, uint b, int sz) { uint r = (a ^ b) & Mask(sz); Logic(r, sz); return r; }

    private void ExecBitOp(int kind, int mode, int reg, int bitNum)
    {
        if (mode == 0)
        {
            int b = bitNum & 31;
            uint mask = 1u << b;
            Z = (D[reg] & mask) == 0;
            switch (kind)
            {
                case 0: Cycles += 6; break;
                case 1: D[reg] ^= mask; Cycles += 8; break;
                case 2: D[reg] &= ~mask; Cycles += 8; break;
                case 3: D[reg] |= mask; Cycles += 8; break;
            }
        }
        else
        {
            int b = bitNum & 7;
            byte mask = (byte)(1 << b);
            uint ea = CalcEa(mode, reg, 1);
            byte v = Read8(ea);
            Z = (v & mask) == 0;
            switch (kind)
            {
                case 0: Cycles += 4; break;
                case 1: Write8(ea, (byte)(v ^ mask)); Cycles += 8; break;
                case 2: Write8(ea, (byte)(v & ~mask)); Cycles += 8; break;
                case 3: Write8(ea, (byte)(v | mask)); Cycles += 8; break;
            }
        }
    }

    private void ExecMove(ushort op, int sz)
    {
        int srcMode = (op >> 3) & 7;
        int srcReg = op & 7;
        int dstMode = (op >> 6) & 7;
        int dstReg = (op >> 9) & 7;

        uint val = ReadEa(srcMode, srcReg, sz);
        Cycles += 4;

        if (dstMode == 1) // MOVEA
        {
            A[dstReg] = sz == 2 ? (uint)(short)val : val;
            return;
        }

        Logic(val, sz);
        WriteEa(dstMode, dstReg, sz, val);
    }

    private void ExecGroup4(ushort op, uint insnPc)
    {
        int mode = (op >> 3) & 7;
        int reg = op & 7;

        // LEA (bit 8 == 1, bits 7..6 == 11)
        if ((op & 0x01C0) == 0x01C0)
        {
            int ax = (op >> 9) & 7;
            A[ax] = CalcControlEa(mode, reg);
            Cycles += 4;
            return;
        }

        // CHK (bit 8 == 1, bits 7..6 == 10)
        if ((op & 0x01C0) == 0x0180)
        {
            int dx = (op >> 9) & 7;
            short bound = (short)ReadEa(mode, reg, 2);
            short val = (short)D[dx];
            Cycles += 10;
            if (val < 0 || val > bound)
            {
                N = val < 0;
                Exception(6, PC);
            }
            return;
        }

        // Handle fixed/register instructions in 0x4E40..0x4E7F
        if ((op & 0xFFF0) == 0x4E40) { Exception(32 + (op & 0xF), PC); return; } // TRAP #n
        if ((op & 0xFFF8) == 0x4E50) // LINK
        {
            short disp = (short)Fetch16();
            uint oldAn = A[reg];
            Push32(oldAn);
            A[reg] = A[7];
            A[7] = (uint)(A[7] + disp);
            Cycles += 16;
            return;
        }
        if ((op & 0xFFF8) == 0x4E58) // UNLK
        {
            A[7] = A[reg];
            A[reg] = Pop32();
            Cycles += 12;
            return;
        }
        if ((op & 0xFFF0) == 0x4E60) // MOVE USP
        {
            if (!S) { Exception(8, insnPc); return; }
            if ((op & 8) != 0) A[reg] = USP;
            else USP = A[reg];
            Cycles += 4;
            return;
        }

        switch (op)
        {
            case 0x4AFC: Exception(4, insnPc); return; // ILLEGAL
            case 0x4E70: Cycles += 132; return; // RESET
            case 0x4E71: Cycles += 4; return; // NOP
            case 0x4E72: // STOP
                {
                    if (!S) { Exception(8, insnPc); return; }
                    SR = (ushort)(Fetch16() & 0xA71F);
                    Stopped = true;
                    Cycles += 4;
                    return;
                }
            case 0x4E73: // RTE
                {
                    if (!S) { Exception(8, insnPc); return; }
                    ushort newSr = (ushort)(Pop16() & 0xA71F);
                    uint newPc = Pop32();
                    SR = newSr;
                    PC = newPc;
                    Cycles += 20;
                    return;
                }
            case 0x4E75: PC = Pop32(); Cycles += 16; return; // RTS
            case 0x4E76: if (V) Exception(7, PC); Cycles += 4; return; // TRAPV
            case 0x4E77: CCR = (ushort)(Pop16() & 0x1F); PC = Pop32(); Cycles += 20; return; // RTR
        }

        if ((op & 0xFFC0) == 0x4E80) // JSR
        {
            uint target = CalcControlEa(mode, reg);
            Push32(PC);
            PC = target;
            Cycles += 12;
            return;
        }
        if ((op & 0xFFC0) == 0x4EC0) // JMP
        {
            PC = CalcControlEa(mode, reg);
            Cycles += 8;
            return;
        }

        // EXT / SWAP / PEA / MOVEM / NBCD / TST / TAS / single-operand ALU
        if ((op & 0xFFF8) == 0x4840) // SWAP
        {
            D[reg] = (D[reg] >> 16) | (D[reg] << 16);
            Logic32(D[reg]);
            Cycles += 4;
            return;
        }
        if ((op & 0xFFF8) == 0x4880) // EXT.W
        {
            uint r = (ushort)(sbyte)D[reg];
            WriteReg(reg, r, 2);
            Logic16(r);
            Cycles += 4;
            return;
        }
        if ((op & 0xFFF8) == 0x48C0) // EXT.L
        {
            uint r = (uint)(short)D[reg];
            D[reg] = r;
            Logic32(r);
            Cycles += 4;
            return;
        }
        if ((op & 0xFFC0) == 0x4840) // PEA
        {
            uint ea = CalcControlEa(mode, reg);
            Push32(ea);
            Cycles += 8;
            return;
        }
        if ((op & 0xFFC0) == 0x4800) // NBCD
        {
            uint v = ReadEaRmw(mode, reg, 1, out uint ea);
            WriteEaRmw(mode, reg, 1, ea, Nbcd(v));
            Cycles += 6;
            return;
        }

        // MOVEM: 0100 1 d 00 1 s mmm rrr (0x4880..0x48FF or 0x4C80..0x4CFF with mode >= 2)
        if ((op & 0xFB80) == 0x4880 && mode >= 2)
        {
            ExecMovem(op, mode, reg);
            return;
        }

        // MOVE from SR (40C0), MOVE to CCR (44C0), MOVE to SR (46C0)
        int sub = (op >> 6) & 0x3F;
        if (sub == 0x03) // MOVE from SR
        {
            WriteEa(mode, reg, 2, SR);
            Cycles += 6;
            return;
        }
        if (sub == 0x13) // MOVE to CCR
        {
            CCR = (ushort)(ReadEa(mode, reg, 2) & 0x1F);
            Cycles += 12;
            return;
        }
        if (sub == 0x1B) // MOVE to SR
        {
            if (!S) { Exception(8, insnPc); return; }
            SR = (ushort)(ReadEa(mode, reg, 2) & 0xA71F);
            Cycles += 12;
            return;
        }

        // TAS (4AC0)
        if ((op & 0xFFC0) == 0x4AC0)
        {
            uint v = ReadEaRmw(mode, reg, 1, out uint ea);
            Logic8(v);
            WriteEaRmw(mode, reg, 1, ea, v | 0x80u);
            Cycles += 4;
            return;
        }

        int sz = DecodeSize((op >> 6) & 3);
        int opKind = (op >> 8) & 0xF;
        switch (opKind)
        {
            case 0x0: // NEGX
                {
                    uint v = ReadEaRmw(mode, reg, sz, out uint ea);
                    WriteEaRmw(mode, reg, sz, ea, Negx(v, sz));
                    Cycles += 4;
                    return;
                }
            case 0x2: // CLR
                {
                    // On 68000, CLR reads the EA before writing 0 (matters for some peripherals).
                    _ = ReadEaRmw(mode, reg, sz, out uint ea);
                    WriteEaRmw(mode, reg, sz, ea, 0);
                    Logic(0, sz);
                    Cycles += 4;
                    return;
                }
            case 0x4: // NEG
                {
                    uint v = ReadEaRmw(mode, reg, sz, out uint ea);
                    WriteEaRmw(mode, reg, sz, ea, Neg(v, sz));
                    Cycles += 4;
                    return;
                }
            case 0x6: // NOT
                {
                    uint v = ReadEaRmw(mode, reg, sz, out uint ea);
                    uint r = (~v) & Mask(sz);
                    Logic(r, sz);
                    WriteEaRmw(mode, reg, sz, ea, r);
                    Cycles += 4;
                    return;
                }
            case 0xA: // TST
                {
                    uint v = ReadEa(mode, reg, sz);
                    Logic(v, sz);
                    Cycles += 4;
                    return;
                }
            default:
                Exception(4, insnPc);
                return;
        }
    }

    private void ExecMovem(ushort op, int mode, int reg)
    {
        bool memToReg = (op & 0x0400) != 0;
        int sz = (op & 0x0040) != 0 ? 4 : 2;
        ushort mask = Fetch16();

        if (!memToReg && mode == 4) // -(An)
        {
            uint addr = A[reg];
            for (int i = 0; i < 16; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                int rIdx = 15 - i;
                uint val = rIdx >= 8 ? A[rIdx - 8] : D[rIdx];
                addr -= (uint)sz;
                WriteMem(addr, val, sz);
                Cycles += sz == 4 ? 8 : 4;
            }
            A[reg] = addr;
            Cycles += 8;
        }
        else if (memToReg && mode == 3) // (An)+
        {
            uint addr = A[reg];
            for (int i = 0; i < 16; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                uint val = ReadMem(addr, sz);
                if (sz == 2) val = (uint)(short)val;
                if (i >= 8) A[i - 8] = val;
                else D[i] = val;
                addr += (uint)sz;
                Cycles += sz == 4 ? 8 : 4;
            }
            A[reg] = addr;
            Cycles += 12;
        }
        else
        {
            uint addr = CalcControlEa(mode, reg);
            for (int i = 0; i < 16; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                if (memToReg)
                {
                    uint val = ReadMem(addr, sz);
                    if (sz == 2) val = (uint)(short)val;
                    if (i >= 8) A[i - 8] = val;
                    else D[i] = val;
                }
                else
                {
                    uint val = i >= 8 ? A[i - 8] : D[i];
                    WriteMem(addr, val, sz);
                }
                addr += (uint)sz;
                Cycles += sz == 4 ? 8 : 4;
            }
            Cycles += memToReg ? 12 : 8;
        }
    }

    private void ExecGroup5(ushort op)
    {
        int szBits = (op >> 6) & 3;
        int mode = (op >> 3) & 7;
        int reg = op & 7;

        if (szBits == 3) // Scc / DBcc
        {
            int cc = (op >> 8) & 0xF;
            if (mode == 1) // DBcc
            {
                uint basePc = PC;
                short disp = (short)Fetch16();
                if (!Cond(cc))
                {
                    ushort cnt = (ushort)((D[reg] & 0xFFFF) - 1);
                    WriteReg(reg, cnt, 2);
                    if (cnt != 0xFFFF)
                    {
                        PC = (uint)(basePc + disp);
                        Cycles += 10;
                        return;
                    }
                    Cycles += 14;
                }
                else Cycles += 12;
                return;
            }
            bool cond = Cond(cc);
            WriteEa(mode, reg, 1, cond ? 0xFFu : 0u);
            Cycles += mode == 0 ? (cond ? 6 : 4) : 8;
            return;
        }

        // ADDQ / SUBQ
        int sz = DecodeSize(szBits);
        uint q = (uint)((op >> 9) & 7);
        if (q == 0) q = 8;
        bool isSub = (op & 0x0100) != 0;

        if (mode == 1) // An: always 32-bit, no flags
        {
            A[reg] = isSub ? A[reg] - q : A[reg] + q;
            Cycles += 8;
            return;
        }

        uint v = ReadEaRmw(mode, reg, sz, out uint ea);
        uint res = isSub ? Sub(q, v, sz) : Add(q, v, sz);
        WriteEaRmw(mode, reg, sz, ea, res);
        Cycles += (sz == 4 && mode == 0) ? 8 : 4;
    }

    private void ExecGroup6(ushort op)
    {
        int cc = (op >> 8) & 0xF;
        uint basePc = PC;
        int disp = (sbyte)(op & 0xFF);
        if (disp == 0) disp = (short)Fetch16();

        if (cc == 1) // BSR
        {
            Push32(PC);
            PC = (uint)(basePc + disp);
            Cycles += 18;
            return;
        }

        if (Cond(cc))
        {
            PC = (uint)(basePc + disp);
            Cycles += 10;
        }
        else Cycles += (op & 0xFF) == 0 ? 12 : 8;
    }

    private void ExecGroup8(ushort op, uint insnPc)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        if (opm == 3) // DIVU
        {
            uint s = ReadEa(mode, rm, 2);
            Divu(s, ref D[reg], PC);
            return;
        }
        if (opm == 7) // DIVS
        {
            uint s = ReadEa(mode, rm, 2);
            Divs(s, ref D[reg], PC);
            return;
        }
        if (opm == 4 && (mode == 0 || mode == 1)) // SBCD
        {
            if (mode == 0)
            {
                uint r = Sbcd(D[rm] & 0xFF, D[reg] & 0xFF);
                WriteReg(reg, r, 1);
                Cycles += 6;
            }
            else
            {
                A[rm] -= (uint)(rm == 7 ? 2 : 1);
                A[reg] -= (uint)(reg == 7 ? 2 : 1);
                uint r = Sbcd(Read8(A[rm]), Read8(A[reg]));
                Write8(A[reg], r);
                Cycles += 18;
            }
            return;
        }

        int sz = DecodeSize(opm & 3);
        if (opm < 3) // OR ea, Dn
        {
            uint s = ReadEa(mode, rm, sz);
            uint r = OrOp(s, ReadReg(reg, sz), sz);
            WriteReg(reg, r, sz);
            Cycles += sz == 4 && mode <= 1 ? 8 : 4;
        }
        else // OR Dn, ea
        {
            uint d = ReadEaRmw(mode, rm, sz, out uint ea);
            WriteEaRmw(mode, rm, sz, ea, OrOp(ReadReg(reg, sz), d, sz));
            Cycles += sz == 4 ? 12 : 8;
        }
    }

    private void ExecSubGroup(ushort op)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        if (opm == 3 || opm == 7) // SUBA
        {
            int sz = opm == 3 ? 2 : 4;
            uint s = ReadEa(mode, rm, sz);
            if (sz == 2) s = (uint)(short)s;
            A[reg] -= s;
            Cycles += sz == 4 ? 8 : 12;
            return;
        }

        if (opm >= 4 && (mode == 0 || mode == 1)) // SUBX
        {
            int sz = DecodeSize(opm & 3);
            if (mode == 0)
            {
                WriteReg(reg, Subx(ReadReg(rm, sz), ReadReg(reg, sz), sz), sz);
                Cycles += sz == 4 ? 8 : 4;
            }
            else
            {
                int step = sz == 1 ? 1 : sz;
                A[rm] -= (uint)(sz == 1 && rm == 7 ? 2 : step);
                A[reg] -= (uint)(sz == 1 && reg == 7 ? 2 : step);
                uint r = Subx(ReadMem(A[rm], sz), ReadMem(A[reg], sz), sz);
                WriteMem(A[reg], r, sz);
                Cycles += sz == 4 ? 30 : 18;
            }
            return;
        }

        int szo = DecodeSize(opm & 3);
        if (opm < 3) // SUB ea, Dn
        {
            uint s = ReadEa(mode, rm, szo);
            WriteReg(reg, Sub(s, ReadReg(reg, szo), szo), szo);
            Cycles += szo == 4 && mode <= 1 ? 8 : 4;
        }
        else // SUB Dn, ea
        {
            uint d = ReadEaRmw(mode, rm, szo, out uint ea);
            WriteEaRmw(mode, rm, szo, ea, Sub(ReadReg(reg, szo), d, szo));
            Cycles += szo == 4 ? 12 : 8;
        }
    }

    private void ExecCmpEorGroup(ushort op)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        if (opm == 3 || opm == 7) // CMPA
        {
            int sz = opm == 3 ? 2 : 4;
            uint s = ReadEa(mode, rm, sz);
            if (sz == 2) s = (uint)(short)s;
            Cmp(s, A[reg], 4);
            Cycles += 6;
            return;
        }

        if (opm >= 4 && mode == 1) // CMPM (Ay)+, (Ax)+
        {
            int sz = DecodeSize(opm & 3);
            uint stepY = (uint)(sz == 1 && rm == 7 ? 2 : sz);
            uint stepX = (uint)(sz == 1 && reg == 7 ? 2 : sz);
            uint ay = A[rm]; A[rm] += stepY;
            uint ax = A[reg]; A[reg] += stepX;
            Cmp(ReadMem(ay, sz), ReadMem(ax, sz), sz);
            Cycles += sz == 4 ? 20 : 12;
            return;
        }

        int szo = DecodeSize(opm & 3);
        if (opm < 3) // CMP ea, Dn
        {
            uint s = ReadEa(mode, rm, szo);
            Cmp(s, ReadReg(reg, szo), szo);
            Cycles += szo == 4 ? 6 : 4;
        }
        else // EOR Dn, ea
        {
            uint d = ReadEaRmw(mode, rm, szo, out uint ea);
            WriteEaRmw(mode, rm, szo, ea, EorOp(ReadReg(reg, szo), d, szo));
            Cycles += szo == 4 ? 8 : 4;
        }
    }

    private void ExecGroupC(ushort op)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        if (opm == 3) // MULU
        {
            uint s = ReadEa(mode, rm, 2);
            D[reg] = Mulu(s, D[reg]);
            return;
        }
        if (opm == 7) // MULS
        {
            uint s = ReadEa(mode, rm, 2);
            D[reg] = Muls(s, D[reg]);
            return;
        }
        if (opm == 4 && (mode == 0 || mode == 1)) // ABCD
        {
            if (mode == 0)
            {
                WriteReg(reg, Abcd(D[rm] & 0xFF, D[reg] & 0xFF), 1);
                Cycles += 6;
            }
            else
            {
                A[rm] -= (uint)(rm == 7 ? 2 : 1);
                A[reg] -= (uint)(reg == 7 ? 2 : 1);
                Write8(A[reg], Abcd(Read8(A[rm]), Read8(A[reg])));
                Cycles += 18;
            }
            return;
        }
        if (opm == 5 && mode == 0) // EXG Dx, Dy
        {
            (D[reg], D[rm]) = (D[rm], D[reg]);
            Cycles += 6;
            return;
        }
        if (opm == 5 && mode == 1) // EXG Ax, Ay
        {
            (A[reg], A[rm]) = (A[rm], A[reg]);
            Cycles += 6;
            return;
        }
        if (opm == 6 && mode == 1) // EXG Dx, Ay
        {
            (D[reg], A[rm]) = (A[rm], D[reg]);
            Cycles += 6;
            return;
        }

        int sz = DecodeSize(opm & 3);
        if (opm < 3) // AND ea, Dn
        {
            uint s = ReadEa(mode, rm, sz);
            WriteReg(reg, AndOp(s, ReadReg(reg, sz), sz), sz);
            Cycles += sz == 4 && mode <= 1 ? 8 : 4;
        }
        else // AND Dn, ea
        {
            uint d = ReadEaRmw(mode, rm, sz, out uint ea);
            WriteEaRmw(mode, rm, sz, ea, AndOp(ReadReg(reg, sz), d, sz));
            Cycles += sz == 4 ? 12 : 8;
        }
    }

    private void ExecAddGroup(ushort op)
    {
        int opm = (op >> 6) & 7;
        int reg = (op >> 9) & 7;
        int mode = (op >> 3) & 7;
        int rm = op & 7;

        if (opm == 3 || opm == 7) // ADDA
        {
            int sz = opm == 3 ? 2 : 4;
            uint s = ReadEa(mode, rm, sz);
            if (sz == 2) s = (uint)(short)s;
            A[reg] += s;
            Cycles += sz == 4 ? 8 : 12;
            return;
        }

        if (opm >= 4 && (mode == 0 || mode == 1)) // ADDX
        {
            int sz = DecodeSize(opm & 3);
            if (mode == 0)
            {
                WriteReg(reg, Addx(ReadReg(rm, sz), ReadReg(reg, sz), sz), sz);
                Cycles += sz == 4 ? 8 : 4;
            }
            else
            {
                A[rm] -= (uint)(sz == 1 && rm == 7 ? 2 : sz);
                A[reg] -= (uint)(sz == 1 && reg == 7 ? 2 : sz);
                uint r = Addx(ReadMem(A[rm], sz), ReadMem(A[reg], sz), sz);
                WriteMem(A[reg], r, sz);
                Cycles += sz == 4 ? 30 : 18;
            }
            return;
        }

        int szo = DecodeSize(opm & 3);
        if (opm < 3) // ADD ea, Dn
        {
            uint s = ReadEa(mode, rm, szo);
            WriteReg(reg, Add(s, ReadReg(reg, szo), szo), szo);
            Cycles += szo == 4 && mode <= 1 ? 8 : 4;
        }
        else // ADD Dn, ea
        {
            uint d = ReadEaRmw(mode, rm, szo, out uint ea);
            WriteEaRmw(mode, rm, szo, ea, Add(ReadReg(reg, szo), d, szo));
            Cycles += szo == 4 ? 12 : 8;
        }
    }

    private void ExecShiftGroup(ushort op)
    {
        int szBits = (op >> 6) & 3;
        bool left = (op & 0x0100) != 0;

        if (szBits == 3) // Memory shift (1 bit, word)
        {
            int kind = (op >> 9) & 3;
            int mode = (op >> 3) & 7;
            int reg = op & 7;
            uint v = ReadEaRmw(mode, reg, 2, out uint ea);
            uint r = Shift(kind, left, v, 1, 2);
            WriteEaRmw(mode, reg, 2, ea, r);
            Cycles += 8;
            return;
        }

        int sz = DecodeSize(szBits);
        int rKind = (op >> 3) & 3;
        int rDst = op & 7;
        int cntSrc = (op >> 9) & 7;
        int cnt = (op & 0x0020) != 0 ? (int)(D[cntSrc] & 63) : (cntSrc == 0 ? 8 : cntSrc);
        WriteReg(rDst, Shift(rKind, left, ReadReg(rDst, sz), cnt, sz), sz);
        Cycles += sz == 4 ? 8 : 6;
    }

    private void ExecLineF(ushort op, uint insnPc)
    {
        if (op == 0xF000 && Log != null)
        {
            var sb = new StringBuilder();
            uint p = PC;
            for (int i = 0; i < 64; i++)
            {
                byte b = Read8(p++);
                if (b == 0) break;
                if (b >= 32 && b < 127) sb.Append((char)b);
                else break;
            }
            if (sb.Length > 0) Log($"[Line-F assert @ 0x{insnPc:X6}] {sb}");
        }
        Exception(11, insnPc);
    }
}
