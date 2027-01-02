using System;
using System.Runtime.InteropServices;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    /// <summary>
    /// Win32 SendInput wrapper for touchpad mouse emulation, on-screen keyboard,
    /// special keys, key combinations, and presentation remote.
    /// </summary>
    public static class InputSimulator
    {
        private const int INPUT_MOUSE = 0;
        private const int INPUT_KEYBOARD = 1;

        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUT
        {
            [FieldOffset(0)]
            public int type;
            [FieldOffset(8)]
            public MOUSEINPUT mi;
            [FieldOffset(8)]
            public KEYBDINPUT ki;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, int dwExtraInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetCursorPos(int x, int y);

        // --- Mouse Simulation ---

        public static void MoveMouse(int dx, int dy)
        {
            try
            {
                mouse_event(MOUSEEVENTF_MOVE, dx, dy, 0, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"MoveMouse error: {ex.Message}");
            }
        }

        public static void SetCursorPosition(int x, int y)
        {
            try { SetCursorPos(x, y); }
            catch (Exception ex) { FileLogger.Debug("InputSimulator", $"SetCursorPosition error: {ex.Message}"); }
        }

        public static void LeftClick()
        {
            try
            {
                mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
                mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"LeftClick error: {ex.Message}");
            }
        }

        public static void RightClick()
        {
            try
            {
                mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, 0);
                mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"RightClick error: {ex.Message}");
            }
        }

        public static void Scroll(int scrollDelta)
        {
            try
            {
                mouse_event(MOUSEEVENTF_WHEEL, 0, 0, (uint)scrollDelta, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"Scroll error: {ex.Message}");
            }
        }

        public static void MouseDown(bool right = false)
        {
            try
            {
                uint flag = right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
                mouse_event(flag, 0, 0, 0, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"MouseDown error: {ex.Message}");
            }
        }

        public static void MouseUp(bool right = false)
        {
            try
            {
                uint flag = right ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
                mouse_event(flag, 0, 0, 0, 0);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"MouseUp error: {ex.Message}");
            }
        }

        // --- Keyboard Simulation ---

        public static void SendText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            try
            {
                var inputs = new INPUT[text.Length * 2];
                int idx = 0;

                foreach (char c in text)
                {
                    // Key down
                    inputs[idx++] = new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        ki = new KEYBDINPUT
                        {
                            wScan = c,
                            dwFlags = KEYEVENTF_UNICODE
                        }
                    };

                    // Key up
                    inputs[idx++] = new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        ki = new KEYBDINPUT
                        {
                            wScan = c,
                            dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
                        }
                    };
                }

                SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                FileLogger.Warning("InputSimulator", $"SendText error: {ex.Message}");
            }
        }

        private static ushort ResolveKey(string keyName)
        {
            if (keyName.Length == 1 && char.IsAsciiLetterOrDigit(keyName[0]))
                return char.ToUpperInvariant(keyName[0]);
            return keyName.ToLowerInvariant() switch
            {
                "esc" or "escape" => 0x1B,
                "tab" => 0x09,
                "enter" or "return" => 0x0D,
                "backspace" or "back" => 0x08,
                "space" => 0x20,
                "up" => 0x26,
                "down" => 0x28,
                "left" => 0x25,
                "right" => 0x27,
                "pgup" or "pageup" => 0x21,
                "pgdn" or "pagedown" => 0x22,
                "home" => 0x24,
                "end" => 0x23,
                "delete" or "del" => 0x2E,
                "f1" => 0x70,
                "f2" => 0x71,
                "f3" => 0x72,
                "f4" => 0x73,
                "f5" => 0x74,
                "f6" => 0x75,
                "f7" => 0x76,
                "f8" => 0x77,
                "f9" => 0x78,
                "f10" => 0x79,
                "f11" => 0x7A,
                "f12" => 0x7B,
                "win" or "windows" => 0x5B,
                _ => 0
            };
        }

        private static bool Extended(ushort key) => key is >= 0x21 and <= 0x28 or 0x2E or 0x5B;

        public static void SendSpecialKey(string keyName)
        {
            var key = ResolveKey(keyName);
            if (key != 0) SendSingleKey(key, Extended(key));
        }

        internal static (ushort Key, bool Up, bool Extended)[] ComboEvents(string key, string[] modifiers)
        {
            ushort main = ResolveKey(key);
            if (main == 0) return [];
            var keys = new List<ushort>();
            foreach (var modifier in modifiers)
            {
                ushort code = modifier.ToLowerInvariant() switch
                {
                    "ctrl" or "control" => 0x11,
                    "alt" => 0x12,
                    "shift" => 0x10,
                    "win" or "windows" => 0x5B,
                    _ => 0
                };
                if (code == 0) return [];
                if (code != main && !keys.Contains(code)) keys.Add(code);
            }
            keys.Add(main);
            return keys.Select(k => (k, false, Extended(k)))
                .Concat(keys.AsEnumerable().Reverse().Select(k => (k, true, Extended(k)))).ToArray();
        }

        public static void SendCombo(string key, string[] modifiers)
        {
            var events = ComboEvents(key, modifiers);
            if (events.Length == 0) return;
            var inputs = events.Select(e => new INPUT
            {
                type = INPUT_KEYBOARD,
                ki = new KEYBDINPUT
                {
                    wVk = e.Key,
                    dwFlags = (e.Up ? KEYEVENTF_KEYUP : 0) | (e.Extended ? KEYEVENTF_EXTENDEDKEY : 0)
                }
            }).ToArray();
            if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length)
                FileLogger.Warning("InputSimulator", "Windows did not accept the full shortcut");
        }

        // --- Presentation Remote ---

        public static void PresentationNext() => SendSingleKey(0x22); // PageDown
        public static void PresentationPrevious() => SendSingleKey(0x21); // PageUp
        public static void PresentationBlankScreen() => SendSingleKey(0x42); // 'B' (PowerPoint blank screen)
        public static void PresentationStart() => SendSingleKey(0x74); // F5

        private static void SendSingleKey(ushort vk, bool extended = false)
        {
            try
            {
                uint extFlag = extended ? KEYEVENTF_EXTENDEDKEY : 0;
                var inputs = new INPUT[2];
                inputs[0] = new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk, dwFlags = extFlag } };
                inputs[1] = new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk, dwFlags = extFlag | KEYEVENTF_KEYUP } };
                SendInput(2, inputs, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                FileLogger.Debug("InputSimulator", $"SendSingleKey error: {ex.Message}");
            }
        }

    }
}
