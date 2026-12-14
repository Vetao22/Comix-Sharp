namespace ComixRecomp.Core.Input;

[Flags]
public enum GenesisButtons : ushort
{
    None  = 0,
    Up    = 1 << 0,
    Down  = 1 << 1,
    Left  = 1 << 2,
    Right = 1 << 3,
    B     = 1 << 4,
    C     = 1 << 5,
    A     = 1 << 6,
    Start = 1 << 7,
    Z     = 1 << 8,
    Y     = 1 << 9,
    X     = 1 << 10,
    Mode  = 1 << 11,
}

/// <summary>
/// Two-port Sega Genesis joypad I/O controller supporting both 3-button and 6-button pads
/// (with TH edge counter and automatic scanline timeout reset).
/// </summary>
public sealed class Joypad
{
    public GenesisButtons Port1 { get; set; }
    public GenesisButtons Port2 { get; set; }
    public bool SixButtonPort1 { get; set; } = true;
    public bool Port2Connected { get; set; } = false;

    private readonly byte[] _data = { 0x7F, 0x7F, 0x7F };
    private readonly byte[] _ctrl = { 0x00, 0x00, 0x00 };
    private readonly int[] _counter = new int[2];
    private readonly int[] _timeout = new int[2];

    public void Reset()
    {
        Array.Fill(_data, (byte)0x7F);
        Array.Clear(_ctrl);
        Array.Clear(_counter);
        Array.Clear(_timeout);
    }

    public void TickScanline()
    {
        for (int p = 0; p < 2; p++)
        {
            if (_timeout[p] > 0 && --_timeout[p] == 0)
                _counter[p] = 0;
        }
    }

    public byte ReadData(int port)
    {
        if (port >= 2) return 0x7F;
        if (port == 1 && !Port2Connected) return (byte)(0x3F | (_data[1] & _ctrl[1] & 0x40));

        bool th = (_ctrl[port] & 0x40) != 0 ? (_data[port] & 0x40) != 0 : true;
        GenesisButtons b = port == 0 ? Port1 : Port2;
        bool sixBtn = port == 0 && SixButtonPort1;

        byte val = ComputePadByte(b, th, sixBtn ? _counter[port] : 0);
        byte mask = _ctrl[port];
        return (byte)((val & ~mask) | (_data[port] & mask));
    }

    public void WriteData(int port, byte val)
    {
        if (port >= 3) return;
        byte prevTh = (byte)(_data[port] & 0x40);
        _data[port] = val;
        if (port < 2 && (_ctrl[port] & 0x40) != 0)
        {
            byte newTh = (byte)(val & 0x40);
            if (prevTh != 0 && newTh == 0)
            {
                _counter[port] = Math.Min(7, _counter[port] + 1);
                _timeout[port] = 25;
            }
            else if (prevTh == 0 && newTh != 0)
            {
                _timeout[port] = 25;
            }
        }
    }

    public byte ReadCtrl(int port) => port < 3 ? _ctrl[port] : (byte)0;
    public void WriteCtrl(int port, byte val) { if (port < 3) _ctrl[port] = val; }

    private static byte ComputePadByte(GenesisButtons b, bool th, int phase)
    {
        int res = th ? 0x40 : 0x00;
        if (th)
        {
            if (phase == 3)
            {
                if (!b.HasFlag(GenesisButtons.C)) res |= 0x20;
                if (!b.HasFlag(GenesisButtons.B)) res |= 0x10;
                if (!b.HasFlag(GenesisButtons.Mode)) res |= 0x08;
                if (!b.HasFlag(GenesisButtons.X)) res |= 0x04;
                if (!b.HasFlag(GenesisButtons.Y)) res |= 0x02;
                if (!b.HasFlag(GenesisButtons.Z)) res |= 0x01;
            }
            else
            {
                if (!b.HasFlag(GenesisButtons.C)) res |= 0x20;
                if (!b.HasFlag(GenesisButtons.B)) res |= 0x10;
                if (!b.HasFlag(GenesisButtons.Right)) res |= 0x08;
                if (!b.HasFlag(GenesisButtons.Left)) res |= 0x04;
                if (!b.HasFlag(GenesisButtons.Down)) res |= 0x02;
                if (!b.HasFlag(GenesisButtons.Up)) res |= 0x01;
            }
        }
        else
        {
            if (phase == 3)
            {
                if (!b.HasFlag(GenesisButtons.Start)) res |= 0x20;
                if (!b.HasFlag(GenesisButtons.A)) res |= 0x10;
            }
            else if (phase >= 4)
            {
                if (!b.HasFlag(GenesisButtons.Start)) res |= 0x20;
                if (!b.HasFlag(GenesisButtons.A)) res |= 0x10;
                res |= 0x0F;
            }
            else
            {
                if (!b.HasFlag(GenesisButtons.Start)) res |= 0x20;
                if (!b.HasFlag(GenesisButtons.A)) res |= 0x10;
                if (!b.HasFlag(GenesisButtons.Down)) res |= 0x02;
                if (!b.HasFlag(GenesisButtons.Up)) res |= 0x01;
            }
        }
        return (byte)res;
    }

    public void SaveState(BinaryWriter w)
    {
        w.Write(_data); w.Write(_ctrl);
        w.Write(_counter[0]); w.Write(_counter[1]);
        w.Write(_timeout[0]); w.Write(_timeout[1]);
    }

    public void LoadState(BinaryReader r)
    {
        r.Read(_data, 0, 3); r.Read(_ctrl, 0, 3);
        _counter[0] = r.ReadInt32(); _counter[1] = r.ReadInt32();
        _timeout[0] = r.ReadInt32(); _timeout[1] = r.ReadInt32();
    }
}
