using ComixRecomp.Core.Config;
using ComixRecomp.Core.Input;
using Silk.NET.Input;

namespace ComixRecomp.Runtime.Input;

public readonly record struct ControllerMenuActions(bool TogglePause, bool Confirm, bool Quit);

/// <summary>
/// Maps keyboard (from GameSettings), ALL connected standardized gamepads (XInput, DualSense, Switch Pro,
/// 8BitDo, etc.), and ALL generic DirectInput/HID joysticks into Mega Drive GenesisButtons.
/// </summary>
public sealed class InputMapper
{
    private readonly Dictionary<GenesisButtons, Key> _keyMap = new();
    private readonly XInputPoller _xinput = new();
    private readonly float _deadzone;
    private readonly bool _enableGenericJoysticks;

    private string? _pendingToast;
    private bool _prevTogglePause;
    private bool _prevConfirm;
    private bool _prevQuit;

    public string? ConsumeConnectionToast()
    {
        string? toast = _pendingToast;
        _pendingToast = null;
        return toast;
    }

    public IReadOnlyDictionary<GenesisButtons, Key> KeyMap => _keyMap;

    public InputMapper(InputSettings settings)
    {
        _deadzone = Math.Clamp(settings.GamepadDeadzone, 0.05f, 0.70f);
        _enableGenericJoysticks = settings.EnableGenericJoysticks;

        (string Name, GenesisButtons Btn, Key Fallback)[] defs =
        [
            ("Up", GenesisButtons.Up, Key.Up),
            ("Down", GenesisButtons.Down, Key.Down),
            ("Left", GenesisButtons.Left, Key.Left),
            ("Right", GenesisButtons.Right, Key.Right),
            ("A", GenesisButtons.A, Key.A),
            ("B", GenesisButtons.B, Key.S),
            ("C", GenesisButtons.C, Key.D),
            ("X", GenesisButtons.X, Key.Q),
            ("Y", GenesisButtons.Y, Key.W),
            ("Z", GenesisButtons.Z, Key.E),
            ("Start", GenesisButtons.Start, Key.Enter),
            ("Mode", GenesisButtons.Mode, Key.Backspace),
        ];

        var claimed = new HashSet<Key>();
        var defaultsPass = new List<(GenesisButtons Btn, Key Key)>();

        // Pass 1: explicit user overrides (entries differing from fallback) take priority;
        // explicit blank / "Unbound" / "None" disables the binding instead of falling back to default.
        foreach (var (name, btn, fallback) in defs)
        {
            if (settings.Keyboard.TryGetValue(name, out string? raw))
            {
                if (IsUnboundName(raw))
                    continue;

                if (TryParseKey(raw, out Key parsed))
                {
                    if (parsed != fallback)
                    {
                        if (claimed.Add(parsed))
                            _keyMap[btn] = parsed;
                    }
                    else
                    {
                        defaultsPass.Add((btn, parsed));
                    }
                }
            }
            else
            {
                defaultsPass.Add((btn, fallback));
            }
        }

        // Pass 2: bind default fallback keys only if not already claimed by a user remap
        foreach (var (btn, k) in defaultsPass)
        {
            if (claimed.Add(k))
                _keyMap[btn] = k;
        }
    }

    public static bool IsUnboundName(string? name)
        => string.IsNullOrWhiteSpace(name)
        || string.Equals(name.Trim(), "Unbound", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name.Trim(), "None", StringComparison.OrdinalIgnoreCase);

    public static bool TryParseKey(string? keyName, out Key key)
    {
        key = default;
        if (IsUnboundName(keyName))
            return false;

        string normalized = NormalizeKeyName(keyName!.Trim());
        return Enum.TryParse(normalized, ignoreCase: true, out key);
    }

    public static string NormalizeKeyName(string keyName) => keyName switch
    {
        "Return" => "Enter",
        "Back" => "Backspace",
        "LeftShift" => "ShiftLeft",
        "RightShift" => "ShiftRight",
        "LeftCtrl" => "ControlLeft",
        "RightCtrl" => "ControlRight",
        "LeftAlt" => "AltLeft",
        "RightAlt" => "AltRight",
        "D0" => "Number0",
        "D1" => "Number1",
        "D2" => "Number2",
        "D3" => "Number3",
        "D4" => "Number4",
        "D5" => "Number5",
        "D6" => "Number6",
        "D7" => "Number7",
        "D8" => "Number8",
        "D9" => "Number9",
        "NumPad0" => "Keypad0",
        "NumPad1" => "Keypad1",
        "NumPad2" => "Keypad2",
        "NumPad3" => "Keypad3",
        "NumPad4" => "Keypad4",
        "NumPad5" => "Keypad5",
        "NumPad6" => "Keypad6",
        "NumPad7" => "Keypad7",
        "NumPad8" => "Keypad8",
        "NumPad9" => "Keypad9",
        _ => keyName,
    };

    public GenesisButtons Poll(IInputContext input)
    {
        GenesisButtons b = GenesisButtons.None;

        for (int k = 0; k < input.Keyboards.Count; k++)
        {
            var kb = input.Keyboards[k];
            if (!kb.IsConnected) continue;
            foreach (var (btn, key) in _keyMap)
            {
                if (kb.IsKeyPressed(key)) b |= btn;
            }
        }

        b |= _xinput.PollButtons(_deadzone, out string? xToast);
        if (xToast != null) _pendingToast = xToast;

        uint gamepadIndexMask = 0;
        for (int g = 0; g < input.Gamepads.Count; g++)
        {
            var gp = input.Gamepads[g];
            if (!gp.IsConnected) continue;
            if ((uint)gp.Index < 32)
                gamepadIndexMask |= 1u << gp.Index;

            b |= MapGamepad(gp);
        }

        if (_enableGenericJoysticks)
        {
            for (int j = 0; j < input.Joysticks.Count; j++)
            {
                var joy = input.Joysticks[j];
                if (!joy.IsConnected) continue;
                if ((uint)joy.Index < 32 && (gamepadIndexMask & (1u << joy.Index)) != 0)
                    continue;
                if (OperatingSystem.IsWindows() && _xinput.HasConnectedController && IsXboxOrXInputName(joy.Name))
                    continue;

                b |= MapGenericJoystick(joy);
            }
        }

        return b;
    }

    private static bool IsXboxOrXInputName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Xbox", StringComparison.OrdinalIgnoreCase)
            || name.Contains("XInput", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Controller (XBOX", StringComparison.OrdinalIgnoreCase);
    }

    public ControllerMenuActions PollMenuActions(IInputContext input)
    {
        var (xPause, xConfirm, xQuit) = _xinput.PollMenuState();
        bool curPause = xPause;
        bool curConfirm = xConfirm;
        bool curQuit = xQuit;

        for (int g = 0; g < input.Gamepads.Count; g++)
        {
            var gp = input.Gamepads[g];
            if (!gp.IsConnected) continue;

            bool home = false, back = false, start = false, aBtn = false;
            var buttons = gp.Buttons;
            for (int i = 0; i < buttons.Count; i++)
            {
                if (!buttons[i].Pressed) continue;
                switch (buttons[i].Name)
                {
                    case ButtonName.Home: home = true; break;
                    case ButtonName.Back: back = true; break;
                    case ButtonName.Start: start = true; break;
                    case ButtonName.A: aBtn = true; break;
                }
            }

            if (home || (back && start)) curPause = true;
            if (aBtn || start) curConfirm = true;
            if (back) curQuit = true;
        }

        if (_enableGenericJoysticks)
        {
            uint gamepadIndexMask = 0;
            for (int g = 0; g < input.Gamepads.Count; g++)
            {
                var gp = input.Gamepads[g];
                if (gp.IsConnected && (uint)gp.Index < 32)
                    gamepadIndexMask |= 1u << gp.Index;
            }

            for (int j = 0; j < input.Joysticks.Count; j++)
            {
                var joy = input.Joysticks[j];
                if (!joy.IsConnected) continue;
                if ((uint)joy.Index < 32 && (gamepadIndexMask & (1u << joy.Index)) != 0)
                    continue;

                bool back = false, start = false, btn0 = false, home = false;
                var buttons = joy.Buttons;
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (!buttons[i].Pressed) continue;
                    int idx = buttons[i].Index;
                    if (idx == 0) btn0 = true;
                    else if (idx == 6 || idx == 8) back = true;
                    else if (idx == 7 || idx == 9) start = true;
                    else if (idx == 12) home = true;
                }

                if (home || (back && start)) curPause = true;
                if (btn0 || start) curConfirm = true;
                if (back) curQuit = true;
            }
        }

        var actions = new ControllerMenuActions(
            TogglePause: curPause && !_prevTogglePause,
            Confirm: curConfirm && !_prevConfirm,
            Quit: curQuit && !_prevQuit);

        _prevTogglePause = curPause;
        _prevConfirm = curConfirm;
        _prevQuit = curQuit;
        return actions;
    }

    public static string GetConnectedControllerSummary(IInputContext input)
    {
        var names = new List<string>();
        uint mask = 0;

        for (int g = 0; g < input.Gamepads.Count; g++)
        {
            var gp = input.Gamepads[g];
            if (!gp.IsConnected) continue;
            if ((uint)gp.Index < 32) mask |= 1u << gp.Index;
            names.Add(string.IsNullOrWhiteSpace(gp.Name) ? $"Gamepad {gp.Index + 1}" : gp.Name.Trim());
        }

        for (int j = 0; j < input.Joysticks.Count; j++)
        {
            var joy = input.Joysticks[j];
            if (!joy.IsConnected) continue;
            if ((uint)joy.Index < 32 && (mask & (1u << joy.Index)) != 0) continue;
            names.Add(string.IsNullOrWhiteSpace(joy.Name) ? $"Joystick {joy.Index + 1}" : joy.Name.Trim());
        }

        return names.Count == 0
            ? "No controller detected"
            : $"{names.Count} controller(s): {string.Join(", ", names)}";
    }

    private GenesisButtons MapGamepad(IGamepad gp)
    {
        GenesisButtons b = GenesisButtons.None;

        var buttons = gp.Buttons;
        for (int i = 0; i < buttons.Count; i++)
        {
            if (!buttons[i].Pressed) continue;
            b |= buttons[i].Name switch
            {
                ButtonName.DPadUp => GenesisButtons.Up,
                ButtonName.DPadDown => GenesisButtons.Down,
                ButtonName.DPadLeft => GenesisButtons.Left,
                ButtonName.DPadRight => GenesisButtons.Right,
                ButtonName.A => GenesisButtons.A,
                ButtonName.B => GenesisButtons.B,
                ButtonName.RightBumper => GenesisButtons.C,
                ButtonName.X => GenesisButtons.X,
                ButtonName.Y => GenesisButtons.Y,
                ButtonName.LeftBumper => GenesisButtons.Z,
                ButtonName.Start => GenesisButtons.Start,
                ButtonName.Back => GenesisButtons.Mode,
                _ => GenesisButtons.None,
            };
        }

        if (gp.Triggers.Count > 0)
        {
            if (gp.Triggers[0].Position > 0.45f)
                b |= GenesisButtons.Z;
            if (gp.Triggers.Count > 1 && gp.Triggers[1].Position > 0.45f)
                b |= GenesisButtons.C;
        }

        if (gp.Thumbsticks.Count > 0)
        {
            var ls = gp.Thumbsticks[0];
            if (ls.Y < -_deadzone) b |= GenesisButtons.Up;
            if (ls.Y > _deadzone) b |= GenesisButtons.Down;
            if (ls.X < -_deadzone) b |= GenesisButtons.Left;
            if (ls.X > _deadzone) b |= GenesisButtons.Right;
        }

        return b;
    }

    private GenesisButtons MapGenericJoystick(IJoystick joy)
    {
        GenesisButtons b = GenesisButtons.None;

        for (int h = 0; h < joy.Hats.Count; h++)
        {
            switch (joy.Hats[h].Position)
            {
                case Position2D.Up: b |= GenesisButtons.Up; break;
                case Position2D.Down: b |= GenesisButtons.Down; break;
                case Position2D.Left: b |= GenesisButtons.Left; break;
                case Position2D.Right: b |= GenesisButtons.Right; break;
                case Position2D.UpLeft: b |= GenesisButtons.Up | GenesisButtons.Left; break;
                case Position2D.UpRight: b |= GenesisButtons.Up | GenesisButtons.Right; break;
                case Position2D.DownLeft: b |= GenesisButtons.Down | GenesisButtons.Left; break;
                case Position2D.DownRight: b |= GenesisButtons.Down | GenesisButtons.Right; break;
            }
        }

        if (joy.Axes.Count >= 2)
        {
            float ax = joy.Axes[0].Position;
            float ay = joy.Axes[1].Position;
            if (ay < -_deadzone) b |= GenesisButtons.Up;
            if (ay > _deadzone) b |= GenesisButtons.Down;
            if (ax < -_deadzone) b |= GenesisButtons.Left;
            if (ax > _deadzone) b |= GenesisButtons.Right;
        }

        var buttons = joy.Buttons;
        for (int i = 0; i < buttons.Count; i++)
        {
            if (!buttons[i].Pressed) continue;
            b |= buttons[i].Index switch
            {
                0 => GenesisButtons.A,
                1 => GenesisButtons.B,
                2 => GenesisButtons.C,
                3 => GenesisButtons.X,
                4 => GenesisButtons.Y,
                5 => GenesisButtons.Z,
                6 => GenesisButtons.Mode,
                7 => GenesisButtons.Start,
                8 => GenesisButtons.Mode,
                9 => GenesisButtons.Start,
                _ => GenesisButtons.None,
            };
        }

        return b;
    }
}
