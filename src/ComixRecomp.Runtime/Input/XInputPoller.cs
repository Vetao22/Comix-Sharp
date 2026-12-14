using System.Runtime.InteropServices;
using ComixRecomp.Core.Input;

namespace ComixRecomp.Runtime.Input;

/// <summary>
/// Native Windows XInput poller so Bluetooth LE (xinputhid), Wireless Adapter, and USB Xbox controllers
/// (Xbox Series X|S Model 1914, Xbox One S/X, Elite Series 2, Xbox 360) work reliably even when GLFW 3.3
/// misses their Bluetooth HID GUIDs or Guide button. Safe no-op on Linux and macOS.
/// </summary>
public sealed class XInputPoller
{
    private const uint ErrorSuccess = 0;

    private const ushort BtnDpadUp = 0x0001;
    private const ushort BtnDpadDown = 0x0002;
    private const ushort BtnDpadLeft = 0x0004;
    private const ushort BtnDpadRight = 0x0008;
    private const ushort BtnStart = 0x0010;
    private const ushort BtnBack = 0x0020;
    private const ushort BtnLeftShoulder = 0x0100;
    private const ushort BtnRightShoulder = 0x0200;
    private const ushort BtnGuide = 0x0400;
    private const ushort BtnA = 0x1000;
    private const ushort BtnB = 0x2000;
    private const ushort BtnX = 0x4000;
    private const ushort BtnY = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    private enum BackendKind { Uninitialized, XInput14Ex, XInput14, XInput13Ex, XInput13, XInput910, None }
    private BackendKind _backend = BackendKind.Uninitialized;

    public int ConnectedMask { get; private set; }
    public bool HasConnectedController => ConnectedMask != 0;

    public GenesisButtons PollButtons(float deadzone, out string? connectionToast)
    {
        connectionToast = null;
        if (!OperatingSystem.IsWindows())
            return GenesisButtons.None;

        GenesisButtons result = GenesisButtons.None;
        int newMask = 0;

        for (uint user = 0; user < 4; user++)
        {
            if (!TryGetState(user, out var state))
                continue;

            int bit = 1 << (int)user;
            newMask |= bit;

            if ((ConnectedMask & bit) == 0)
                connectionToast = $"XBOX / XINPUT CONTROLLER {user + 1} CONNECTED";

            ushort w = state.Gamepad.wButtons;
            if ((w & BtnDpadUp) != 0) result |= GenesisButtons.Up;
            if ((w & BtnDpadDown) != 0) result |= GenesisButtons.Down;
            if ((w & BtnDpadLeft) != 0) result |= GenesisButtons.Left;
            if ((w & BtnDpadRight) != 0) result |= GenesisButtons.Right;

            // Fixed 6-button Sega Genesis layout
            if ((w & BtnA) != 0) result |= GenesisButtons.A;
            if ((w & BtnB) != 0) result |= GenesisButtons.B;
            if ((w & BtnRightShoulder) != 0 || state.Gamepad.bRightTrigger > 115) result |= GenesisButtons.C;
            if ((w & BtnX) != 0) result |= GenesisButtons.X;
            if ((w & BtnY) != 0) result |= GenesisButtons.Y;
            if ((w & BtnLeftShoulder) != 0 || state.Gamepad.bLeftTrigger > 115) result |= GenesisButtons.Z;
            if ((w & BtnStart) != 0) result |= GenesisButtons.Start;
            if ((w & BtnBack) != 0) result |= GenesisButtons.Mode;

            // Win32 XInput Y-axis: +32767 is UP, -32768 is DOWN
            float lx = state.Gamepad.sThumbLX / 32767f;
            float ly = state.Gamepad.sThumbLY / 32767f;
            if (ly > deadzone) result |= GenesisButtons.Up;
            if (ly < -deadzone) result |= GenesisButtons.Down;
            if (lx < -deadzone) result |= GenesisButtons.Left;
            if (lx > deadzone) result |= GenesisButtons.Right;
        }

        if (connectionToast == null && (ConnectedMask & ~newMask) != 0)
        {
            int disconnectedBits = ConnectedMask & ~newMask;
            for (int u = 0; u < 4; u++)
            {
                if ((disconnectedBits & (1 << u)) != 0)
                {
                    connectionToast = $"XBOX / XINPUT CONTROLLER {u + 1} DISCONNECTED";
                    break;
                }
            }
        }

        ConnectedMask = newMask;
        return result;
    }

    public (bool PausePressed, bool ConfirmPressed, bool QuitPressed) PollMenuState()
    {
        if (!OperatingSystem.IsWindows())
            return (false, false, false);

        bool pause = false, confirm = false, quit = false;
        for (uint user = 0; user < 4; user++)
        {
            if (!TryGetState(user, out var state))
                continue;

            ushort w = state.Gamepad.wButtons;
            if ((w & BtnGuide) != 0 || (w & (BtnBack | BtnStart)) == (BtnBack | BtnStart))
                pause = true;
            if ((w & (BtnA | BtnStart)) != 0)
                confirm = true;
            if ((w & BtnBack) != 0)
                quit = true;
        }
        return (pause, confirm, quit);
    }

    private bool TryGetState(uint userIndex, out XInputState state)
    {
        state = default;
        if (_backend == BackendKind.None)
            return false;

        if (_backend == BackendKind.Uninitialized)
            DetectBackend();

        try
        {
            uint res = _backend switch
            {
                BackendKind.XInput14Ex => XInputGetStateEx14(userIndex, out state),
                BackendKind.XInput14 => XInputGetState14(userIndex, out state),
                BackendKind.XInput13Ex => XInputGetStateEx13(userIndex, out state),
                BackendKind.XInput13 => XInputGetState13(userIndex, out state),
                BackendKind.XInput910 => XInputGetState910(userIndex, out state),
                _ => 1,
            };
            return res == ErrorSuccess;
        }
        catch
        {
            _backend = BackendKind.None;
            return false;
        }
    }

    private void DetectBackend()
    {
        BackendKind[] candidates =
        {
            BackendKind.XInput14Ex,
            BackendKind.XInput14,
            BackendKind.XInput13Ex,
            BackendKind.XInput13,
            BackendKind.XInput910,
        };

        foreach (var candidate in candidates)
        {
            try
            {
                XInputState dummy = default;
                uint r = candidate switch
                {
                    BackendKind.XInput14Ex => XInputGetStateEx14(0, out dummy),
                    BackendKind.XInput14 => XInputGetState14(0, out dummy),
                    BackendKind.XInput13Ex => XInputGetStateEx13(0, out dummy),
                    BackendKind.XInput13 => XInputGetState13(0, out dummy),
                    BackendKind.XInput910 => XInputGetState910(0, out dummy),
                    _ => 1,
                };
                if (r == ErrorSuccess || r == 1167) // ERROR_DEVICE_NOT_CONNECTED
                {
                    _backend = candidate;
                    return;
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        _backend = BackendKind.None;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "#100", ExactSpelling = true)]
    private static extern uint XInputGetStateEx14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState", ExactSpelling = true)]
    private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_3.dll", EntryPoint = "#100", ExactSpelling = true)]
    private static extern uint XInputGetStateEx13(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState", ExactSpelling = true)]
    private static extern uint XInputGetState13(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState", ExactSpelling = true)]
    private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);
}
