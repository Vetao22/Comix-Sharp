using System.Reflection;
using ComixRecomp.Core;

namespace ComixRecomp.Runtime.Input;

/// <summary>
/// Registers additional SDL2/GLFW gamepad mappings for Bluetooth and USB controllers (Xbox Bluetooth,
/// DualSense/DualShock Bluetooth, Switch Pro Bluetooth, 8BitDo Bluetooth, Sega 6-button USB, etc.)
/// plus optional user gamecontrollerdb.txt in AppPaths.DataDir.
/// </summary>
public static class GamepadDatabase
{
    private static bool _installed;

    private static readonly string[] BuiltInTemplates =
    {
        // Microsoft Xbox Wireless / Bluetooth Controllers (Xbox One S, Xbox Series X|S Model 1914, Elite Series 2)
        "030000005e040000fd02000000000000,Xbox One S Controller (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a4,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000005e040000fd02000003090000,Xbox One S Controller (BT),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a3,righty:a4,lefttrigger:a2,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000005e040000e002000000000000,Xbox One S Wireless (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a3,righty:a4,lefttrigger:a2,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000005e040000e002000003090000,Xbox One S Wireless (BT),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a3,righty:a4,lefttrigger:a2,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000005e040000130b000000000000,Xbox Series X|S Controller (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a4,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000005e040000130b000005050000,Xbox Series X|S Controller (BT),a:b0,b:b1,x:b3,y:b4,leftshoulder:b6,rightshoulder:b7,back:b10,start:b11,guide:b12,leftstick:b13,rightstick:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a5,righttrigger:a4,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000005e040000050b000000000000,Xbox Elite Series 2 (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,back:b6,start:b7,leftstick:b8,rightstick:b9,leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a4,righttrigger:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000005e040000220b000005050000,Xbox Elite Series 2 (BT),a:b0,b:b1,x:b3,y:b4,leftshoulder:b6,rightshoulder:b7,back:b10,start:b11,guide:b12,leftstick:b13,rightstick:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,lefttrigger:a5,righttrigger:a4,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",

        // Sony DualSense / DualSense Edge / DualShock 4 (USB & Bluetooth)
        "030000004c050000e60c000000000000,PS5 DualSense Controller,a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000004c050000e60c000000010000,PS5 DualSense (Bluetooth),a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000004c050000f20d000000010000,PS5 DualSense Edge (Bluetooth),a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000004c050000cc09000000000000,PS4 DualShock 4 V2,a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000004c050000cc09000000810000,PS4 DualShock 4 V2 (Bluetooth),a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000004c050000c405000000810000,PS4 DualShock 4 V1 (Bluetooth),a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a3,righttrigger:a4,back:b8,start:b9,guide:b12,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",

        // Nintendo Switch Pro & NSO Sega Genesis Control Pad (USB & Bluetooth)
        "030000007e0500000920000000000000,Nintendo Switch Pro Controller,a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,back:b8,start:b9,leftstick:b10,rightstick:b11,guide:b12,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000007e0500000920000001800000,Nintendo Switch Pro (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,back:b8,start:b9,leftstick:b10,rightstick:b11,guide:b12,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000007e0500001520000000000000,Nintendo NSO Sega Genesis Pad,a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,start:b9,back:b8,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "050000007e0500002520000001800000,Nintendo NSO Sega Genesis (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,start:b9,back:b8,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",

        // 8BitDo & Retro-Bit Sega Genesis / Saturn 6-Button & 8-Button (USB & Bluetooth)
        "03000000c82d00000151000000000000,8BitDo M30 Modkit,a:b1,b:b2,x:b0,y:b4,leftshoulder:b6,rightshoulder:b7,start:b11,back:b10,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "03000000c82d00000650000000000000,8BitDo M30,a:b0,b:b1,x:b3,y:b4,leftshoulder:b6,rightshoulder:b7,lefttrigger:b8,righttrigger:b9,start:b11,back:b10,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "05000000c82d00000650000001000000,8BitDo M30 (Bluetooth),a:b0,b:b1,x:b3,y:b4,leftshoulder:b6,rightshoulder:b7,lefttrigger:b8,righttrigger:b9,start:b11,back:b10,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "03000000c82d00001251000000000000,8BitDo M30 Wired,a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,start:b7,back:b6,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "05000000c82d00000160000001000000,8BitDo SN30 Pro (Bluetooth),a:b1,b:b0,x:b4,y:b3,leftshoulder:b6,rightshoulder:b7,lefttrigger:a5,righttrigger:a4,back:b10,start:b11,leftstick:b13,rightstick:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "05000000c82d00000161000001000000,8BitDo Pro 2 (Bluetooth),a:b1,b:b0,x:b4,y:b3,leftshoulder:b6,rightshoulder:b7,lefttrigger:a5,righttrigger:a4,back:b10,start:b11,leftstick:b13,rightstick:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "03000000632500007505000000000000,Retro-Bit Sega Genesis/Saturn 8-Button USB,a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,start:b9,back:b8,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "03000000790000001100000000000000,Retro-Bit / Generic Sega USB Pad,a:b2,b:b1,x:b3,y:b0,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,start:b9,back:b8,leftx:a0,lefty:a1,",
        "03000000d81d00000b00000000000000,Sega Genesis/Mega Drive USB 6-Button,a:b1,b:b2,x:b0,y:b4,leftshoulder:b6,rightshoulder:b5,start:b7,back:b8,leftx:a0,lefty:a1,",

        // Google Stadia, Amazon Luna, Logitech, Generic USB
        "05000000d11800000094000001010000,Google Stadia Controller (Bluetooth),a:b0,b:b1,x:b2,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:a4,righttrigger:a5,back:b6,start:b7,guide:b8,leftstick:b9,rightstick:b10,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "05000000710100001904000000010000,Amazon Luna Controller (Bluetooth),a:b0,b:b1,x:b3,y:b4,leftshoulder:b6,rightshoulder:b7,lefttrigger:a3,righttrigger:a4,back:b10,start:b11,guide:b12,leftstick:b13,rightstick:b14,leftx:a0,lefty:a1,rightx:a2,righty:a5,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "030000006d04000016c2000000000000,Logitech Dual Action / F310,a:b1,b:b2,x:b0,y:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,back:b8,start:b9,leftstick:b10,rightstick:b11,leftx:a0,lefty:a1,rightx:a2,righty:a3,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
        "03000000790000000600000000000000,Generic USB Joystick,a:b2,b:b1,x:b3,y:b0,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,back:b8,start:b9,leftx:a0,lefty:a1,rightx:a3,righty:a4,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,",
    };

    public static void InstallExtraMappings()
    {
        if (_installed) return;
        _installed = true;

        try
        {
            Type? glfwType = Type.GetType("Silk.NET.GLFW.Glfw, Silk.NET.GLFW");
            if (glfwType == null) return;

            MethodInfo? getApi = glfwType.GetMethod("GetApi", BindingFlags.Public | BindingFlags.Static, Type.DefaultBinder, Type.EmptyTypes, null);
            object? glfw = getApi?.Invoke(null, null);
            if (glfw == null) return;

            MethodInfo? updateMethod = glfwType.GetMethod("UpdateGamepadMappings", BindingFlags.Public | BindingFlags.Instance, Type.DefaultBinder, new[] { typeof(string) }, null);
            if (updateMethod == null) return;

            string platform = OperatingSystem.IsWindows() ? "Windows"
                : OperatingSystem.IsMacOS() ? "Mac OS X"
                : "Linux";

            var lines = new List<string>(BuiltInTemplates.Length);
            foreach (string tpl in BuiltInTemplates)
                lines.Add($"{tpl}platform:{platform},");

            updateMethod.Invoke(glfw, new object[] { string.Join('\n', lines) });

            string userDb = Path.Combine(AppPaths.DataDir, "gamecontrollerdb.txt");
            if (File.Exists(userDb))
            {
                string content = File.ReadAllText(userDb);
                if (!string.IsNullOrWhiteSpace(content))
                    updateMethod.Invoke(glfw, new object[] { content });
            }
        }
        catch
        {
            // Non-GLFW backend or unsupported runtime: fall back to native XInput / raw IJoystick polling cleanly.
        }
    }
}
