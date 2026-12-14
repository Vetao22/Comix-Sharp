using System.Runtime.CompilerServices;

namespace ComixRecomp.Sound;

public interface IZ80Bus
{
    byte Read(ushort addr);
    void Write(ushort addr, byte val);
    byte In(ushort port);
    void Out(ushort port, byte val);
}

/// <summary>Full Z80 CPU core tailored for Sega Mega Drive / GEMS sound drivers.</summary>
public sealed class Z80
{
    // Flags: S Z Y H X P/V N C
    private const byte F_C = 0x01;
    private const byte F_N = 0x02;
    private const byte F_PV = 0x04;
    private const byte F_X = 0x08;
    private const byte F_H = 0x10;
    private const byte F_Y = 0x20;
    private const byte F_Z = 0x40;
    private const byte F_S = 0x80;

    private static readonly byte[] SzTable = new byte[256];
    private static readonly byte[] SzpTable = new byte[256];

    static Z80()
    {
        for (int i = 0; i < 256; i++)
        {
            byte f = (byte)(i & (F_S | F_Y | F_X));
            if (i == 0) f |= F_Z;
            SzTable[i] = f;
            int bits = System.Numerics.BitOperations.PopCount((uint)i);
            if ((bits & 1) == 0) f |= F_PV;
            SzpTable[i] = f;
        }
    }

    public byte A, F, B, C, D, E, H, L;
    public byte A2, F2, B2, C2, D2, E2, H2, L2;
    public ushort IX, IY, SP, PC;
    public byte I, R;
    public bool IFF1, IFF2, Halted;
    public byte IM;
    private bool _eiDelay;
    private bool _intLine;
    private readonly IZ80Bus _bus;

    public Z80(IZ80Bus bus) => _bus = bus;

    private ushort AF { get => (ushort)(A << 8 | F); set { A = (byte)(value >> 8); F = (byte)value; } }
    private ushort BC { get => (ushort)(B << 8 | C); set { B = (byte)(value >> 8); C = (byte)value; } }
    private ushort DE { get => (ushort)(D << 8 | E); set { D = (byte)(value >> 8); E = (byte)value; } }
    private ushort HL { get => (ushort)(H << 8 | L); set { H = (byte)(value >> 8); L = (byte)value; } }

    public void Reset()
    {
        A = F = B = C = D = E = H = L = 0xFF;
        A2 = F2 = B2 = C2 = D2 = E2 = H2 = L2 = 0xFF;
        IX = IY = 0xFFFF;
        SP = 0xFFFF;
        PC = 0;
        I = R = 0;
        IFF1 = IFF2 = Halted = false;
        IM = 0;
        _eiDelay = false;
        _intLine = false;
    }

    public void SetInt(bool asserted) => _intLine = asserted;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte Fetch() { R = (byte)((R & 0x80) | ((R + 1) & 0x7F)); return _bus.Read(PC++); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort Fetch16() { byte lo = Fetch(); byte hi = Fetch(); return (ushort)(lo | (hi << 8)); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Push16(ushort v) { _bus.Write(--SP, (byte)(v >> 8)); _bus.Write(--SP, (byte)v); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort Pop16() { byte lo = _bus.Read(SP++); byte hi = _bus.Read(SP++); return (ushort)(lo | (hi << 8)); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private byte ReadR(int r) => r switch
    {
        0 => B, 1 => C, 2 => D, 3 => E, 4 => H, 5 => L, 6 => _bus.Read(HL), _ => A
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteR(int r, byte v)
    {
        switch (r)
        {
            case 0: B = v; break; case 1: C = v; break; case 2: D = v; break; case 3: E = v; break;
            case 4: H = v; break; case 5: L = v; break; case 6: _bus.Write(HL, v); break; case 7: A = v; break;
        }
    }

    private byte ReadRIdx(int r, ushort idx, byte disp, bool useIdx)
    {
        if (useIdx && r == 6) return _bus.Read((ushort)(idx + (sbyte)disp));
        return r switch
        {
            0 => B, 1 => C, 2 => D, 3 => E,
            4 => useIdx ? (byte)(idx >> 8) : H,
            5 => useIdx ? (byte)idx : L,
            6 => _bus.Read(HL),
            _ => A
        };
    }

    private bool Cond(int cc) => cc switch
    {
        0 => (F & F_Z) == 0,
        1 => (F & F_Z) != 0,
        2 => (F & F_C) == 0,
        3 => (F & F_C) != 0,
        4 => (F & F_PV) == 0,
        5 => (F & F_PV) != 0,
        6 => (F & F_S) == 0,
        _ => (F & F_S) != 0,
    };

    public int Step()
    {
        if (_eiDelay)
        {
            _eiDelay = false;
            IFF1 = IFF2 = true;
            // Execute the next instruction before taking INT
        }
        else if (_intLine && IFF1)
        {
            Halted = false;
            IFF1 = IFF2 = false;
            R = (byte)((R & 0x80) | ((R + 1) & 0x7F));
            if (IM == 2)
            {
                Push16(PC);
                ushort vec = (ushort)((I << 8) | 0xFF);
                PC = (ushort)(_bus.Read(vec) | (_bus.Read((ushort)(vec + 1)) << 8));
                return 19;
            }
            Push16(PC);
            PC = 0x0038;
            return 13;
        }

        if (Halted) return 4;

        byte op = Fetch();
        if (op == 0xDD) return ExecIdx(ref IX);
        if (op == 0xFD) return ExecIdx(ref IY);
        if (op == 0xCB) return ExecCB();
        if (op == 0xED) return ExecED();
        return ExecMain(op);
    }

    private int ExecMain(byte op)
    {
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        int p = y >> 1, q = y & 1;

        if (x == 0)
        {
            switch (z)
            {
                case 0:
                    switch (y)
                    {
                        case 0: return 4; // NOP
                        case 1: (A, A2) = (A2, A); (F, F2) = (F2, F); return 4; // EX AF,AF'
                        case 2: { sbyte d = (sbyte)Fetch(); if (--B != 0) { PC = (ushort)(PC + d); return 13; } return 8; } // DJNZ
                        case 3: { sbyte d = (sbyte)Fetch(); PC = (ushort)(PC + d); return 12; } // JR d
                        default: { sbyte d = (sbyte)Fetch(); if (Cond(y - 4)) { PC = (ushort)(PC + d); return 12; } return 7; } // JR cc,d
                    }
                case 1:
                    if (q == 0) { SetRP(p, Fetch16()); return 10; } // LD rp,nn
                    HL = Add16(HL, GetRP(p)); return 11; // ADD HL,rp
                case 2:
                    switch (y)
                    {
                        case 0: _bus.Write(BC, A); return 7;
                        case 1: A = _bus.Read(BC); return 7;
                        case 2: _bus.Write(DE, A); return 7;
                        case 3: A = _bus.Read(DE); return 7;
                        case 4: { ushort a = Fetch16(); _bus.Write(a, L); _bus.Write((ushort)(a + 1), H); return 16; }
                        case 5: { ushort a = Fetch16(); L = _bus.Read(a); H = _bus.Read((ushort)(a + 1)); return 16; }
                        case 6: _bus.Write(Fetch16(), A); return 13;
                        default: A = _bus.Read(Fetch16()); return 13;
                    }
                case 3:
                    if (q == 0) SetRP(p, (ushort)(GetRP(p) + 1));
                    else SetRP(p, (ushort)(GetRP(p) - 1));
                    return 6;
                case 4:
                    WriteR(y, Inc8(ReadR(y)));
                    return y == 6 ? 11 : 4;
                case 5:
                    WriteR(y, Dec8(ReadR(y)));
                    return y == 6 ? 11 : 4;
                case 6:
                    WriteR(y, Fetch());
                    return y == 6 ? 10 : 7;
                case 7:
                    switch (y)
                    {
                        case 0: { byte c = (byte)(A >> 7); A = (byte)((A << 1) | c); F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | c); return 4; } // RLCA
                        case 1: { byte c = (byte)(A & 1); A = (byte)((A >> 1) | (c << 7)); F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | c); return 4; } // RRCA
                        case 2: { byte c = (byte)(A >> 7); A = (byte)((A << 1) | (F & 1)); F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | c); return 4; } // RLA
                        case 3: { byte c = (byte)(A & 1); A = (byte)((A >> 1) | ((F & 1) << 7)); F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | c); return 4; } // RRA
                        case 4: Daa(); return 4;
                        case 5: A = (byte)~A; F = (byte)((F & (F_S | F_Z | F_PV | F_C)) | F_H | F_N | (A & (F_Y | F_X))); return 4; // CPL
                        case 6: F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | F_C); return 4; // SCF
                        default: { byte c = (byte)(F & F_C); F = (byte)((F & (F_S | F_Z | F_PV)) | (A & (F_Y | F_X)) | (c != 0 ? F_H : F_C)); return 4; } // CCF
                    }
            }
        }

        if (x == 1)
        {
            if (op == 0x76) { Halted = true; return 4; }
            WriteR(y, ReadR(z));
            return (y == 6 || z == 6) ? 7 : 4;
        }

        if (x == 2)
        {
            Alu8(y, ReadR(z));
            return z == 6 ? 7 : 4;
        }

        // x == 3
        switch (z)
        {
            case 0: if (Cond(y)) { PC = Pop16(); return 11; } return 5; // RET cc
            case 1:
                if (q == 0) { SetRP2(p, Pop16()); return 10; }
                switch (p)
                {
                    case 0: PC = Pop16(); return 10; // RET
                    case 1: (B, B2) = (B2, B); (C, C2) = (C2, C); (D, D2) = (D2, D); (E, E2) = (E2, E); (H, H2) = (H2, H); (L, L2) = (L2, L); return 4; // EXX
                    case 2: PC = HL; return 4; // JP (HL)
                    default: SP = HL; return 6; // LD SP,HL
                }
            case 2: { ushort a = Fetch16(); if (Cond(y)) PC = a; return 10; } // JP cc,nn
            case 3:
                switch (y)
                {
                    case 0: PC = Fetch16(); return 10; // JP nn
                    case 2: _bus.Out((ushort)((A << 8) | Fetch()), A); return 11; // OUT (n),A
                    case 3: A = _bus.In((ushort)((A << 8) | Fetch())); return 11; // IN A,(n)
                    case 4: { byte lo = _bus.Read(SP), hi = _bus.Read((ushort)(SP + 1)); _bus.Write(SP, L); _bus.Write((ushort)(SP + 1), H); L = lo; H = hi; return 19; } // EX (SP),HL
                    case 5: (D, H) = (H, D); (E, L) = (L, E); return 4; // EX DE,HL
                    case 6: IFF1 = IFF2 = false; _eiDelay = false; return 4; // DI
                    default: _eiDelay = true; return 4; // EI
                }
            case 4: { ushort a = Fetch16(); if (Cond(y)) { Push16(PC); PC = a; return 17; } return 10; } // CALL cc,nn
            case 5:
                if (q == 0) { Push16(GetRP2(p)); return 11; }
                if (p == 0) { ushort a = Fetch16(); Push16(PC); PC = a; return 17; }
                return 4;
            case 6: Alu8(y, Fetch()); return 7; // ALU A,n
            default: Push16(PC); PC = (ushort)(y * 8); return 11; // RST
        }
    }

    private int ExecCB()
    {
        byte op = Fetch();
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        byte v = ReadR(z);
        int cyc = z == 6 ? 15 : 8;
        if (x == 0) WriteR(z, RotShift(y, v));
        else if (x == 1) { BitTest(y, v); if (z == 6) cyc = 12; }
        else if (x == 2) WriteR(z, (byte)(v & ~(1 << y)));
        else WriteR(z, (byte)(v | (1 << y)));
        return cyc;
    }

    private int ExecED()
    {
        byte op = Fetch();
        int x = op >> 6, y = (op >> 3) & 7, z = op & 7;
        int p = y >> 1, q = y & 1;

        if (x == 1)
        {
            switch (z)
            {
                case 0:
                    {
                        byte v = _bus.In(BC);
                        if (y != 6) WriteR(y, v);
                        F = (byte)((F & F_C) | SzpTable[v]);
                        return 12;
                    }
                case 1: _bus.Out(BC, y == 6 ? (byte)0 : ReadR(y)); return 12;
                case 2:
                    HL = q == 0 ? Sbc16(HL, GetRP(p)) : Adc16(HL, GetRP(p));
                    return 15;
                case 3:
                    {
                        ushort a = Fetch16();
                        if (q == 0) { ushort v = GetRP(p); _bus.Write(a, (byte)v); _bus.Write((ushort)(a + 1), (byte)(v >> 8)); }
                        else { SetRP(p, (ushort)(_bus.Read(a) | (_bus.Read((ushort)(a + 1)) << 8))); }
                        return 20;
                    }
                case 4: { byte a = A; A = 0; Alu8(2, a); return 8; } // NEG
                case 5: PC = Pop16(); if (y == 1) IFF1 = IFF2; else IFF1 = IFF2; return 14; // RETN/RETI
                case 6: IM = (y & 3) switch { 0 => 0, 2 => 1, 3 => 2, _ => 0 }; return 8;
                case 7:
                    switch (y)
                    {
                        case 0: I = A; return 9;
                        case 1: R = A; return 9;
                        case 2: A = I; F = (byte)((F & F_C) | SzTable[A] | (IFF2 ? F_PV : 0)); return 9;
                        case 3: A = R; F = (byte)((F & F_C) | SzTable[A] | (IFF2 ? F_PV : 0)); return 9;
                        case 4: // RRD
                            {
                                byte m = _bus.Read(HL);
                                _bus.Write(HL, (byte)((A << 4) | (m >> 4)));
                                A = (byte)((A & 0xF0) | (m & 0x0F));
                                F = (byte)((F & F_C) | SzpTable[A]);
                                return 18;
                            }
                        case 5: // RLD
                            {
                                byte m = _bus.Read(HL);
                                _bus.Write(HL, (byte)((m << 4) | (A & 0x0F)));
                                A = (byte)((A & 0xF0) | (m >> 4));
                                F = (byte)((F & F_C) | SzpTable[A]);
                                return 18;
                            }
                        default: return 8;
                    }
            }
        }
        if (x == 2 && y >= 4 && z <= 3) return ExecBlock(y, z);
        return 8;
    }

    private int ExecBlock(int y, int z)
    {
        int step = (y & 1) == 0 ? 1 : -1;
        bool repeat = y >= 6;
        switch (z)
        {
            case 0: // LDI/LDD/LDIR/LDDR
                {
                    byte v = _bus.Read(HL);
                    _bus.Write(DE, v);
                    HL = (ushort)(HL + step); DE = (ushort)(DE + step); BC = (ushort)(BC - 1);
                    byte n = (byte)(v + A);
                    F = (byte)((F & (F_S | F_Z | F_C)) | (n & F_X) | ((n & 2) != 0 ? F_Y : 0) | (BC != 0 ? F_PV : 0));
                    if (repeat && BC != 0) { PC -= 2; return 21; }
                    return 16;
                }
            case 1: // CPI/CPD/CPIR/CPDR
                {
                    byte v = _bus.Read(HL);
                    byte res = (byte)(A - v);
                    bool h = ((A ^ v ^ res) & 0x10) != 0;
                    HL = (ushort)(HL + step); BC = (ushort)(BC - 1);
                    byte n = (byte)(res - (h ? 1 : 0));
                    F = (byte)((F & F_C) | F_N | (SzTable[res] & (F_S | F_Z)) | (h ? F_H : 0) | (n & F_X) | ((n & 2) != 0 ? F_Y : 0) | (BC != 0 ? F_PV : 0));
                    if (repeat && BC != 0 && res != 0) { PC -= 2; return 21; }
                    return 16;
                }
            default:
                return 16;
        }
    }

    private int ExecIdx(ref ushort idx)
    {
        byte op = Fetch();
        if (op == 0xDD) return ExecIdx(ref IX);
        if (op == 0xFD) return ExecIdx(ref IY);
        if (op == 0xCB)
        {
            sbyte disp = (sbyte)Fetch();
            byte cb = Fetch();
            ushort addr = (ushort)(idx + disp);
            int x = cb >> 6, y = (cb >> 3) & 7, z = cb & 7;
            byte v = _bus.Read(addr);
            if (x == 0) { byte r = RotShift(y, v); _bus.Write(addr, r); if (z != 6) WriteR(z, r); return 23; }
            if (x == 1) { BitTest(y, v); return 20; }
            if (x == 2) { byte r = (byte)(v & ~(1 << y)); _bus.Write(addr, r); if (z != 6) WriteR(z, r); return 23; }
            { byte r = (byte)(v | (1 << y)); _bus.Write(addr, r); if (z != 6) WriteR(z, r); return 23; }
        }

        int xo = op >> 6, yo = (op >> 3) & 7, zo = op & 7;
        int p = yo >> 1, q = yo & 1;

        if (xo == 0)
        {
            switch (zo)
            {
                case 1:
                    if (q == 0 && p == 2) { idx = Fetch16(); return 14; }
                    if (q == 1) { idx = Add16(idx, p == 2 ? idx : GetRP(p)); return 15; }
                    break;
                case 2:
                    if (yo == 4) { ushort a = Fetch16(); _bus.Write(a, (byte)idx); _bus.Write((ushort)(a + 1), (byte)(idx >> 8)); return 20; }
                    if (yo == 5) { ushort a = Fetch16(); idx = (ushort)(_bus.Read(a) | (_bus.Read((ushort)(a + 1)) << 8)); return 20; }
                    break;
                case 3:
                    if (p == 2) { idx = (ushort)(q == 0 ? idx + 1 : idx - 1); return 10; }
                    break;
                case 4:
                    if (yo == 6) { sbyte d = (sbyte)Fetch(); ushort a = (ushort)(idx + d); _bus.Write(a, Inc8(_bus.Read(a))); return 23; }
                    if (yo == 4) { idx = (ushort)((Inc8((byte)(idx >> 8)) << 8) | (idx & 0xFF)); return 8; }
                    if (yo == 5) { idx = (ushort)((idx & 0xFF00) | Inc8((byte)idx)); return 8; }
                    break;
                case 5:
                    if (yo == 6) { sbyte d = (sbyte)Fetch(); ushort a = (ushort)(idx + d); _bus.Write(a, Dec8(_bus.Read(a))); return 23; }
                    if (yo == 4) { idx = (ushort)((Dec8((byte)(idx >> 8)) << 8) | (idx & 0xFF)); return 8; }
                    if (yo == 5) { idx = (ushort)((idx & 0xFF00) | Dec8((byte)idx)); return 8; }
                    break;
                case 6:
                    if (yo == 6) { sbyte d = (sbyte)Fetch(); byte n = Fetch(); _bus.Write((ushort)(idx + d), n); return 19; }
                    if (yo == 4) { idx = (ushort)((Fetch() << 8) | (idx & 0xFF)); return 11; }
                    if (yo == 5) { idx = (ushort)((idx & 0xFF00) | Fetch()); return 11; }
                    break;
            }
        }
        else if (xo == 1 && op != 0x76)
        {
            if (yo == 6 || zo == 6)
            {
                sbyte d = (sbyte)Fetch();
                if (yo == 6) _bus.Write((ushort)(idx + d), ReadR(zo));
                else WriteR(yo, _bus.Read((ushort)(idx + d)));
                return 19;
            }
            byte val = ReadRIdx(zo, idx, 0, true);
            if (yo == 4) idx = (ushort)((val << 8) | (idx & 0xFF));
            else if (yo == 5) idx = (ushort)((idx & 0xFF00) | val);
            else WriteR(yo, val);
            return 8;
        }
        else if (xo == 2)
        {
            if (zo == 6) { sbyte d = (sbyte)Fetch(); Alu8(yo, _bus.Read((ushort)(idx + d))); return 19; }
            Alu8(yo, ReadRIdx(zo, idx, 0, true));
            return 8;
        }
        else if (xo == 3)
        {
            if (op == 0xE1) { idx = Pop16(); return 14; }
            if (op == 0xE5) { Push16(idx); return 15; }
            if (op == 0xE9) { PC = idx; return 8; }
            if (op == 0xF9) { SP = idx; return 10; }
            if (op == 0xE3)
            {
                byte lo = _bus.Read(SP), hi = _bus.Read((ushort)(SP + 1));
                _bus.Write(SP, (byte)idx); _bus.Write((ushort)(SP + 1), (byte)(idx >> 8));
                idx = (ushort)(lo | (hi << 8));
                return 23;
            }
        }
        return ExecMain(op);
    }

    // ---- ALU / Register helpers ----------------------------------------------------------------
    private ushort GetRP(int p) => p switch { 0 => BC, 1 => DE, 2 => HL, _ => SP };
    private void SetRP(int p, ushort v) { switch (p) { case 0: BC = v; break; case 1: DE = v; break; case 2: HL = v; break; case 3: SP = v; break; } }
    private ushort GetRP2(int p) => p switch { 0 => BC, 1 => DE, 2 => HL, _ => AF };
    private void SetRP2(int p, ushort v) { switch (p) { case 0: BC = v; break; case 1: DE = v; break; case 2: HL = v; break; case 3: AF = v; break; } }

    private byte Inc8(byte v)
    {
        byte r = (byte)(v + 1);
        F = (byte)((F & F_C) | SzTable[r] | ((v & 0x0F) == 0x0F ? F_H : 0) | (v == 0x7F ? F_PV : 0));
        return r;
    }

    private byte Dec8(byte v)
    {
        byte r = (byte)(v - 1);
        F = (byte)((F & F_C) | F_N | SzTable[r] | ((v & 0x0F) == 0 ? F_H : 0) | (v == 0x80 ? F_PV : 0));
        return r;
    }

    private ushort Add16(ushort a, ushort b)
    {
        int sum = a + b;
        byte hi = (byte)(sum >> 8);
        F = (byte)((F & (F_S | F_Z | F_PV)) | (hi & (F_Y | F_X)) | ((((a & 0xFFF) + (b & 0xFFF)) > 0xFFF) ? F_H : 0) | (sum > 0xFFFF ? F_C : 0));
        return (ushort)sum;
    }

    private ushort Adc16(ushort a, ushort b)
    {
        int c = F & 1;
        int sum = a + b + c;
        ushort r = (ushort)sum;
        F = (byte)((r >> 8 & (F_S | F_Y | F_X)) | (r == 0 ? F_Z : 0) |
                   ((((a & 0xFFF) + (b & 0xFFF) + c) > 0xFFF) ? F_H : 0) |
                   ((((a ^ r) & (b ^ r) & 0x8000) != 0) ? F_PV : 0) |
                   (sum > 0xFFFF ? F_C : 0));
        return r;
    }

    private ushort Sbc16(ushort a, ushort b)
    {
        int c = F & 1;
        int diff = a - b - c;
        ushort r = (ushort)diff;
        F = (byte)(F_N | (r >> 8 & (F_S | F_Y | F_X)) | (r == 0 ? F_Z : 0) |
                   ((((a & 0xFFF) - (b & 0xFFF) - c) < 0) ? F_H : 0) |
                   ((((a ^ b) & (a ^ r) & 0x8000) != 0) ? F_PV : 0) |
                   (diff < 0 ? F_C : 0));
        return r;
    }

    private void Alu8(int op, byte v)
    {
        switch (op)
        {
            case 0: // ADD
                {
                    int s = A + v;
                    byte r = (byte)s;
                    F = (byte)(SzTable[r] | (((A ^ v ^ r) & 0x10) != 0 ? F_H : 0) | (((A ^ r) & (v ^ r) & 0x80) != 0 ? F_PV : 0) | (s > 0xFF ? F_C : 0));
                    A = r;
                    break;
                }
            case 1: // ADC
                {
                    int c = F & 1, s = A + v + c;
                    byte r = (byte)s;
                    F = (byte)(SzTable[r] | (((A ^ v ^ r) & 0x10) != 0 ? F_H : 0) | (((A ^ r) & (v ^ r) & 0x80) != 0 ? F_PV : 0) | (s > 0xFF ? F_C : 0));
                    A = r;
                    break;
                }
            case 2: // SUB
                {
                    int d = A - v;
                    byte r = (byte)d;
                    F = (byte)(F_N | SzTable[r] | (((A ^ v ^ r) & 0x10) != 0 ? F_H : 0) | (((A ^ v) & (A ^ r) & 0x80) != 0 ? F_PV : 0) | (d < 0 ? F_C : 0));
                    A = r;
                    break;
                }
            case 3: // SBC
                {
                    int c = F & 1, d = A - v - c;
                    byte r = (byte)d;
                    F = (byte)(F_N | SzTable[r] | (((A ^ v ^ r) & 0x10) != 0 ? F_H : 0) | (((A ^ v) & (A ^ r) & 0x80) != 0 ? F_PV : 0) | (d < 0 ? F_C : 0));
                    A = r;
                    break;
                }
            case 4: A &= v; F = (byte)(SzpTable[A] | F_H); break; // AND
            case 5: A ^= v; F = SzpTable[A]; break; // XOR
            case 6: A |= v; F = SzpTable[A]; break; // OR
            case 7: // CP
                {
                    int d = A - v;
                    byte r = (byte)d;
                    F = (byte)(F_N | (SzTable[r] & (F_S | F_Z)) | (v & (F_Y | F_X)) | (((A ^ v ^ r) & 0x10) != 0 ? F_H : 0) | (((A ^ v) & (A ^ r) & 0x80) != 0 ? F_PV : 0) | (d < 0 ? F_C : 0));
                    break;
                }
        }
    }

    private byte RotShift(int op, byte v)
    {
        byte r, c;
        switch (op)
        {
            case 0: c = (byte)(v >> 7); r = (byte)((v << 1) | c); break; // RLC
            case 1: c = (byte)(v & 1); r = (byte)((v >> 1) | (c << 7)); break; // RRC
            case 2: c = (byte)(v >> 7); r = (byte)((v << 1) | (F & 1)); break; // RL
            case 3: c = (byte)(v & 1); r = (byte)((v >> 1) | ((F & 1) << 7)); break; // RR
            case 4: c = (byte)(v >> 7); r = (byte)(v << 1); break; // SLA
            case 5: c = (byte)(v & 1); r = (byte)((sbyte)v >> 1); break; // SRA
            case 6: c = (byte)(v >> 7); r = (byte)((v << 1) | 1); break; // SLL
            default: c = (byte)(v & 1); r = (byte)(v >> 1); break; // SRL
        }
        F = (byte)(SzpTable[r] | c);
        return r;
    }

    private void BitTest(int bit, byte v)
    {
        byte m = (byte)(v & (1 << bit));
        F = (byte)((F & F_C) | F_H | (m == 0 ? F_Z | F_PV : 0) | (m & F_S) | (v & (F_Y | F_X)));
    }

    private void Daa()
    {
        byte a = A;
        byte corr = 0;
        bool c = (F & F_C) != 0;
        if ((F & F_H) != 0 || (a & 0x0F) > 9) corr |= 0x06;
        if (c || a > 0x99) { corr |= 0x60; c = true; }
        byte res = (F & F_N) != 0 ? (byte)(a - corr) : (byte)(a + corr);
        F = (byte)((F & F_N) | SzpTable[res] | (((a ^ res) & 0x10) != 0 ? F_H : 0) | (c ? F_C : 0));
        A = res;
    }

    public void SaveState(BinaryWriter w)
    {
        w.Write(A); w.Write(F); w.Write(B); w.Write(C); w.Write(D); w.Write(E); w.Write(H); w.Write(L);
        w.Write(A2); w.Write(F2); w.Write(B2); w.Write(C2); w.Write(D2); w.Write(E2); w.Write(H2); w.Write(L2);
        w.Write(IX); w.Write(IY); w.Write(SP); w.Write(PC);
        w.Write(I); w.Write(R); w.Write(IFF1); w.Write(IFF2); w.Write(Halted); w.Write(IM);
        w.Write(_eiDelay); w.Write(_intLine);
    }

    public void LoadState(BinaryReader r)
    {
        A = r.ReadByte(); F = r.ReadByte(); B = r.ReadByte(); C = r.ReadByte();
        D = r.ReadByte(); E = r.ReadByte(); H = r.ReadByte(); L = r.ReadByte();
        A2 = r.ReadByte(); F2 = r.ReadByte(); B2 = r.ReadByte(); C2 = r.ReadByte();
        D2 = r.ReadByte(); E2 = r.ReadByte(); H2 = r.ReadByte(); L2 = r.ReadByte();
        IX = r.ReadUInt16(); IY = r.ReadUInt16(); SP = r.ReadUInt16(); PC = r.ReadUInt16();
        I = r.ReadByte(); R = r.ReadByte(); IFF1 = r.ReadBoolean(); IFF2 = r.ReadBoolean();
        Halted = r.ReadBoolean(); IM = r.ReadByte();
        _eiDelay = r.ReadBoolean(); _intLine = r.ReadBoolean();
    }
}
