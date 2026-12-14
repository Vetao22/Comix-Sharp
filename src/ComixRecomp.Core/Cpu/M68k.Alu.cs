using System.Runtime.CompilerServices;

namespace ComixRecomp.Core.Cpu;

// Arithmetic / logic helpers with exact 68000 flag semantics. Used by the interpreter AND by generated code.
public sealed partial class M68k
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Mask(int sz) => sz == 1 ? 0xFFu : sz == 2 ? 0xFFFFu : 0xFFFFFFFFu;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Msb(int sz) => sz == 1 ? 0x80u : sz == 2 ? 0x8000u : 0x80000000u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint SignExtend(uint v, int sz) => sz == 1 ? (uint)(sbyte)v : sz == 2 ? (uint)(short)v : v;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetNZ(uint res, int sz)
    {
        uint m = Mask(sz);
        N = (res & Msb(sz)) != 0;
        Z = (res & m) == 0;
    }

    /// <summary>N/Z from result, V=C=0 (MOVE, logic ops, TST, ...).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Logic(uint res, int sz)
    {
        N = (res & Msb(sz)) != 0;
        Z = (res & Mask(sz)) == 0;
        V = false; C = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public void Logic8(uint r) { N = (r & 0x80) != 0; Z = (byte)r == 0; V = C = false; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public void Logic16(uint r) { N = (r & 0x8000) != 0; Z = (ushort)r == 0; V = C = false; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public void Logic32(uint r) { N = (int)r < 0; Z = r == 0; V = C = false; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Add(uint s, uint d, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        s &= m; d &= m;
        ulong r = (ulong)s + d;
        uint res = (uint)r & m;
        X = C = r > m;
        V = ((s ^ res) & (d ^ res) & msb) != 0;
        N = (res & msb) != 0;
        Z = res == 0;
        return res;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Sub(uint s, uint d, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        s &= m; d &= m;
        uint res = (d - s) & m;
        X = C = s > d;
        V = ((s ^ d) & (res ^ d) & msb) != 0;
        N = (res & msb) != 0;
        Z = res == 0;
        return res;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Cmp(uint s, uint d, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        s &= m; d &= m;
        uint res = (d - s) & m;
        C = s > d;
        V = ((s ^ d) & (res ^ d) & msb) != 0;
        N = (res & msb) != 0;
        Z = res == 0;
    }

    public uint Addx(uint s, uint d, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        s &= m; d &= m;
        ulong r = (ulong)s + d + (X ? 1u : 0u);
        uint res = (uint)r & m;
        X = C = r > m;
        V = ((s ^ res) & (d ^ res) & msb) != 0;
        N = (res & msb) != 0;
        if (res != 0) Z = false;
        return res;
    }

    public uint Subx(uint s, uint d, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        s &= m; d &= m;
        ulong r = (ulong)d - s - (X ? 1u : 0u);
        uint res = (uint)r & m;
        X = C = ((ulong)s + (X ? 1u : 0u)) > d;
        V = ((s ^ d) & (res ^ d) & msb) != 0;
        N = (res & msb) != 0;
        if (res != 0) Z = false;
        return res;
    }

    public uint Neg(uint d, int sz) => Sub(d, 0, sz);
    public uint Negx(uint d, int sz) => Subx(d, 0, sz);

    // ---- BCD -----------------------------------------------------------------------------------
    public uint Abcd(uint s, uint d)
    {
        uint res = (s & 0xF) + (d & 0xF) + (X ? 1u : 0u);
        uint vtmp = ~res;
        if (res > 9) res += 6;
        res += (s & 0xF0) + (d & 0xF0);
        X = C = res > 0x99;
        if (C) res -= 0xA0;
        V = (vtmp & res & 0x80) != 0;
        N = (res & 0x80) != 0;
        res &= 0xFF;
        if (res != 0) Z = false;
        return res;
    }

    public uint Sbcd(uint s, uint d)
    {
        uint res = (d & 0xF) - (s & 0xF) - (X ? 1u : 0u);
        uint vtmp = ~res;
        if (res > 9) res -= 6;
        res += (d & 0xF0) - (s & 0xF0);
        X = C = res > 0x99;
        if (C) res += 0xA0;
        res &= 0xFF;
        V = (vtmp & res & 0x80) != 0;
        N = (res & 0x80) != 0;
        if (res != 0) Z = false;
        return res;
    }

    public uint Nbcd(uint d)
    {
        uint res = (0x9Au - d - (X ? 1u : 0u)) & 0xFF;
        if (res != 0x9A)
        {
            uint vtmp = ~res;
            if ((res & 0x0F) == 0xA) res = (res & 0xF0) + 0x10;
            res &= 0xFF;
            V = (vtmp & res & 0x80) != 0;
            if (res != 0) Z = false;
            C = X = true;
        }
        else { V = false; C = X = false; }
        N = (res & 0x80) != 0;
        return res;
    }

    // ---- Multiply / divide ---------------------------------------------------------------------
    public uint Mulu(uint s, uint d)
    {
        uint r = (s & 0xFFFF) * (d & 0xFFFF);
        Logic32(r);
        int ones = System.Numerics.BitOperations.PopCount(s & 0xFFFF);
        Cycles += 38 + 2 * ones;
        return r;
    }

    public uint Muls(uint s, uint d)
    {
        uint r = (uint)((short)s * (short)d);
        Logic32(r);
        uint t = (s & 0xFFFF) << 1;
        int changes = System.Numerics.BitOperations.PopCount((t ^ (t >> 1)) & 0xFFFF);
        Cycles += 38 + 2 * changes;
        return r;
    }

    /// <summary>Returns false (after raising the exception) on division by zero.</summary>
    public bool Divu(uint s, ref uint d, uint returnPc)
    {
        s &= 0xFFFF;
        if (s == 0) { Exception(5, returnPc); return false; }
        uint q = d / s, r = d % s;
        Cycles += 136;
        if (q > 0xFFFF) { V = true; N = true; C = false; return true; }
        d = (r << 16) | q;
        N = (q & 0x8000) != 0; Z = q == 0; V = C = false;
        return true;
    }

    public bool Divs(uint s, ref uint d, uint returnPc)
    {
        int sv = (short)s;
        if (sv == 0) { Exception(5, returnPc); return false; }
        Cycles += 156;
        int dv = (int)d;
        if (dv == int.MinValue && sv == -1) { V = true; N = true; C = false; return true; }
        int q = dv / sv, r = dv % sv;
        if (q < short.MinValue || q > short.MaxValue) { V = true; N = true; C = false; return true; }
        d = ((uint)(ushort)r << 16) | (ushort)q;
        N = (q & 0x8000) != 0; Z = (ushort)q == 0; V = C = false;
        return true;
    }

    // ---- Shifts / rotates ----------------------------------------------------------------------
    // kind: 0=AS 1=LS 2=ROX 3=RO ; left: direction
    public uint Shift(int kind, bool left, uint v, int cnt, int sz)
    {
        uint m = Mask(sz), msb = Msb(sz);
        int bits = sz * 8;
        v &= m;
        Cycles += 2 * cnt;
        uint res = v;
        switch (kind)
        {
            case 0: // arithmetic
                if (left)
                {
                    if (cnt == 0) { C = false; V = false; }
                    else if (cnt < bits)
                    {
                        res = (v << cnt) & m;
                        X = C = ((v >> (bits - cnt)) & 1) != 0;
                        uint vm = (m << (bits - cnt - 1)) & m;
                        uint t = v & vm;
                        V = t != 0 && t != vm;
                    }
                    else
                    {
                        res = 0;
                        X = C = cnt == bits && (v & 1) != 0;
                        V = v != 0;
                    }
                }
                else
                {
                    bool neg = (v & msb) != 0;
                    if (cnt == 0) C = false;
                    else if (cnt < bits)
                    {
                        X = C = ((v >> (cnt - 1)) & 1) != 0;
                        res = v >> cnt;
                        if (neg) res |= (m << (bits - cnt)) & m;
                    }
                    else { res = neg ? m : 0; X = C = neg; }
                    V = false;
                }
                break;
            case 1: // logical
                if (left)
                {
                    if (cnt == 0) C = false;
                    else if (cnt <= bits) { X = C = ((v >> (bits - cnt)) & 1) != 0; res = cnt == bits ? 0 : (v << cnt) & m; }
                    else { res = 0; X = C = false; }
                }
                else
                {
                    if (cnt == 0) C = false;
                    else if (cnt <= bits) { X = C = ((v >> (cnt - 1)) & 1) != 0; res = cnt == bits ? 0 : v >> cnt; }
                    else { res = 0; X = C = false; }
                }
                V = false;
                break;
            case 2: // rotate through X
                {
                    bool x = X;
                    for (int i = 0; i < cnt; i++)
                    {
                        if (left) { bool o = (res & msb) != 0; res = ((res << 1) | (x ? 1u : 0u)) & m; x = o; }
                        else { bool o = (res & 1) != 0; res = (res >> 1) | (x ? msb : 0); x = o; }
                    }
                    X = x; C = x; V = false;
                    break;
                }
            default: // rotate
                if (cnt == 0) C = false;
                else
                {
                    int r = cnt % bits;
                    if (r != 0)
                        res = left ? ((v << r) | (v >> (bits - r))) & m : ((v >> r) | (v << (bits - r))) & m;
                    C = left ? (res & 1) != 0 : (res & msb) != 0;
                }
                V = false;
                break;
        }
        N = (res & msb) != 0;
        Z = res == 0;
        return res;
    }

    // ---- Conditions ----------------------------------------------------------------------------
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Cond(int cc) => cc switch
    {
        0 => true,
        1 => false,
        2 => !C && !Z,          // HI
        3 => C || Z,            // LS
        4 => !C,                // CC
        5 => C,                 // CS
        6 => !Z,                // NE
        7 => Z,                 // EQ
        8 => !V,                // VC
        9 => V,                 // VS
        10 => !N,               // PL
        11 => N,                // MI
        12 => N == V,           // GE
        13 => N != V,           // LT
        14 => !Z && N == V,     // GT
        _ => Z || N != V,       // LE
    };
}
