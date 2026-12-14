namespace ComixRecomp.Recompiler;

public enum InsnKind
{
    Normal,
    BranchCond,
    BranchUncond,
    Call,
    Jump,
    Return,
    Dbcc,
    Trap,
    Trap1,
    Illegal,
    LineA,
    LineF,
    Stop,
}

public readonly record struct DecodedInsn(
    uint Address,
    int Size,
    ushort Opcode,
    InsnKind Kind,
    uint? Target,
    bool EndsBlock,
    int Cycles);

/// <summary>Exact 68000 instruction length and control-flow decoder for static analysis and C# emission.</summary>
public static class M68kDecoder
{
    public static ushort ReadU16(byte[] rom, uint addr) =>
        addr + 1 < rom.Length ? (ushort)((rom[addr] << 8) | rom[addr + 1]) : (ushort)0;

    public static uint ReadU32(byte[] rom, uint addr) =>
        addr + 3 < rom.Length ? ((uint)ReadU16(rom, addr) << 16) | ReadU16(rom, addr + 2) : 0;

    private static int EaExtSize(int mode, int reg, int sz)
    {
        switch (mode)
        {
            case 0: case 1: case 2: case 3: case 4: return 0;
            case 5: case 6: return 2;
            case 7:
                return reg switch
                {
                    0 or 2 or 3 => 2,
                    1 => 4,
                    4 => sz == 4 ? 4 : 2,
                    _ => -1,
                };
            default: return -1;
        }
    }

    private static bool ValidEa(int mode, int reg) => mode <= 6 || reg <= 4;

    public static bool TryDecode(byte[] rom, uint pc, out DecodedInsn insn)
    {
        insn = default;
        if (pc + 2 > rom.Length || (pc & 1) != 0) return false;

        ushort op = ReadU16(rom, pc);
        int top = op >> 12;
        int mode = (op >> 3) & 7;
        int reg = op & 7;
        int sz = 2; // total bytes starting from 2

        switch (top)
        {
            case 0x0:
                if ((op & 0x0100) != 0)
                {
                    if (mode == 1) { sz += 2; break; } // MOVEP
                    if (!ValidEa(mode, reg)) return false;
                    int e = EaExtSize(mode, reg, 1);
                    if (e < 0) return false;
                    sz += e;
                    break;
                }
                else
                {
                    int hi = (op >> 9) & 7;
                    if (hi == 4)
                    {
                        if (!ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 1);
                        if (e < 0) return false;
                        sz += 2 + e;
                        break;
                    }
                    if (hi == 7) return false;
                    int sb = (op >> 6) & 3;
                    if (sb == 3) return false;
                    int opSz = sb == 0 ? 1 : sb == 1 ? 2 : 4;
                    if (mode == 7 && reg == 4 && (hi == 0 || hi == 1 || hi == 5))
                    {
                        if (opSz == 4) return false;
                        sz += 2;
                        break;
                    }
                    if (!ValidEa(mode, reg)) return false;
                    int e2 = EaExtSize(mode, reg, opSz);
                    if (e2 < 0) return false;
                    sz += (opSz == 4 ? 4 : 2) + e2;
                    break;
                }

            case 0x1:
            case 0x2:
            case 0x3:
                {
                    int opSz = top == 1 ? 1 : top == 2 ? 4 : 2;
                    int dstMode = (op >> 6) & 7;
                    int dstReg = (op >> 9) & 7;
                    if (!ValidEa(mode, reg) || (dstMode == 7 && dstReg > 1)) return false;
                    int eSrc = EaExtSize(mode, reg, opSz);
                    int eDst = EaExtSize(dstMode, dstReg, opSz);
                    if (eSrc < 0 || eDst < 0) return false;
                    sz += eSrc + eDst;
                    break;
                }

            case 0x4:
                {
                    if ((op & 0x01C0) == 0x01C0) // LEA
                    {
                        int e = EaExtSize(mode, reg, 4);
                        if (e < 0 || mode <= 1 || mode == 3 || mode == 4 || (mode == 7 && reg == 4)) return false;
                        sz += e;
                        break;
                    }
                    if ((op & 0x01C0) == 0x0180) // CHK
                    {
                        int e = EaExtSize(mode, reg, 2);
                        if (e < 0 || mode == 1) return false;
                        sz += e;
                        break;
                    }
                    if ((op & 0xFFF0) == 0x4E40) // TRAP #n
                    {
                        bool isTrap1 = (op & 0xF) == 1;
                        insn = new DecodedInsn(pc, 2, op, isTrap1 ? InsnKind.Trap1 : InsnKind.Trap, null, false, 38);
                        return pc + 2 <= rom.Length;
                    }
                    if ((op & 0xFFF8) == 0x4E50) { sz += 2; break; } // LINK
                    if ((op & 0xFFF8) == 0x4E58 || (op & 0xFFF0) == 0x4E60 || op == 0x4E70 || op == 0x4E71 || op == 0x4E76) break;
                    if (op == 0x4AFC) { insn = new(pc, 2, op, InsnKind.Illegal, null, true, 34); return true; }
                    if (op == 0x4E72) { insn = new(pc, 4, op, InsnKind.Stop, null, true, 4); return pc + 4 <= rom.Length; }
                    if (op == 0x4E73 || op == 0x4E75 || op == 0x4E77)
                    {
                        insn = new(pc, 2, op, InsnKind.Return, null, true, 16);
                        return true;
                    }
                    if ((op & 0xFFC0) == 0x4E80 || (op & 0xFFC0) == 0x4EC0) // JSR / JMP
                    {
                        bool isJmp = (op & 0x40) != 0;
                        if (mode <= 1 || mode == 3 || mode == 4 || (mode == 7 && reg == 4)) return false;
                        int e = EaExtSize(mode, reg, 4);
                        if (e < 0) return false;
                        sz += e;
                        uint? tgt = null;
                        if (mode == 7 && reg == 0) tgt = (uint)(short)ReadU16(rom, pc + 2);
                        else if (mode == 7 && reg == 1) tgt = ReadU32(rom, pc + 2);
                        else if (mode == 7 && reg == 2) tgt = (uint)(pc + 2 + (short)ReadU16(rom, pc + 2));
                        insn = new(pc, sz, op, isJmp ? InsnKind.Jump : InsnKind.Call, tgt, isJmp, 12);
                        return pc + sz <= rom.Length;
                    }
                    if ((op & 0xFFF8) == 0x4840 || (op & 0xFFF8) == 0x4880 || (op & 0xFFF8) == 0x48C0) break; // SWAP/EXT
                    if ((op & 0xFFC0) == 0x4840) // PEA
                    {
                        if (mode <= 1 || mode == 3 || mode == 4 || (mode == 7 && reg == 4)) return false;
                        int e = EaExtSize(mode, reg, 4);
                        if (e < 0) return false;
                        sz += e;
                        break;
                    }
                    if ((op & 0xFB80) == 0x4880 && mode >= 2) // MOVEM
                    {
                        if (!ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 4);
                        if (e < 0) return false;
                        sz += 2 + e;
                        break;
                    }
                    if ((op & 0xFFC0) == 0x4800 || (op & 0xFFC0) == 0x4AC0) // NBCD / TAS
                    {
                        if (!ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 1);
                        if (e < 0) return false;
                        sz += e;
                        break;
                    }
                    int sub = (op >> 6) & 0x3F;
                    if (sub == 0x03 || sub == 0x13 || sub == 0x1B) // SR/CCR
                    {
                        if (!ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 2);
                        if (e < 0) return false;
                        sz += e;
                        break;
                    }
                    int sb4 = (op >> 6) & 3;
                    int opKind = (op >> 8) & 0xF;
                    if (sb4 == 3 || (opKind != 0 && opKind != 2 && opKind != 4 && opKind != 6 && opKind != 0xA)) return false;
                    if (!ValidEa(mode, reg)) return false;
                    int opSz4 = sb4 == 0 ? 1 : sb4 == 1 ? 2 : 4;
                    int e4 = EaExtSize(mode, reg, opSz4);
                    if (e4 < 0) return false;
                    sz += e4;
                    break;
                }

            case 0x5:
                {
                    int sb5 = (op >> 6) & 3;
                    if (sb5 == 3)
                    {
                        if (mode == 1) // DBcc
                        {
                            uint tgt = (uint)(pc + 2 + (short)ReadU16(rom, pc + 2));
                            insn = new(pc, 4, op, InsnKind.Dbcc, tgt, false, 10);
                            return pc + 4 <= rom.Length;
                        }
                        if (!ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 1);
                        if (e < 0) return false;
                        sz += e;
                        break;
                    }
                    if (!ValidEa(mode, reg)) return false;
                    int e5 = EaExtSize(mode, reg, sb5 == 0 ? 1 : sb5 == 1 ? 2 : 4);
                    if (e5 < 0) return false;
                    sz += e5;
                    break;
                }

            case 0x6:
                {
                    int cc = (op >> 8) & 0xF;
                    int disp = (sbyte)(op & 0xFF);
                    if (disp == 0)
                    {
                        if (pc + 4 > rom.Length) return false;
                        disp = (short)ReadU16(rom, pc + 2);
                        sz = 4;
                    }
                    uint tgt = (uint)(pc + 2 + disp);
                    var kind = cc == 0 ? InsnKind.BranchUncond : cc == 1 ? InsnKind.Call : InsnKind.BranchCond;
                    insn = new(pc, sz, op, kind, tgt, cc == 0, 10);
                    return true;
                }

            case 0x7:
                if ((op & 0x0100) != 0) return false;
                break;

            case 0x8:
            case 0x9:
            case 0xB:
            case 0xC:
            case 0xD:
                {
                    int opm = (op >> 6) & 7;
                    if (top == 0x8 && opm == 4 && mode <= 1) break; // SBCD
                    if (top == 0xC && ((opm == 4 && mode <= 1) || (opm == 5 && mode <= 1) || (opm == 6 && mode == 1))) break; // ABCD / EXG
                    if ((top == 0x9 || top == 0xD) && opm >= 4 && mode <= 1) break; // SUBX / ADDX
                    if (top == 0xB && opm >= 4 && mode == 1) break; // CMPM
                    int opSz = (opm == 3) ? 2 : (opm == 7) ? 4 : (opm & 3) switch { 0 => 1, 1 => 2, 2 => 4, _ => -1 };
                    if (opSz < 0 || !ValidEa(mode, reg)) return false;
                    int e = EaExtSize(mode, reg, opSz);
                    if (e < 0) return false;
                    sz += e;
                    break;
                }

            case 0xA:
                insn = new(pc, 2, op, InsnKind.LineA, null, true, 34);
                return true;

            case 0xE:
                {
                    int sb = (op >> 6) & 3;
                    if (sb == 3)
                    {
                        if ((op & 0x0800) != 0 || !ValidEa(mode, reg)) return false;
                        int e = EaExtSize(mode, reg, 2);
                        if (e < 0) return false;
                        sz += e;
                    }
                    break;
                }

            case 0xF:
                insn = new(pc, 2, op, InsnKind.LineF, null, true, 34);
                return true;
        }

        if (pc + sz > rom.Length) return false;
        insn = new(pc, sz, op, InsnKind.Normal, null, false, 6);
        return true;
    }
}
