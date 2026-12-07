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

        public static void SendSpecialKey(string keyName)
        {
            string lower = keyName.ToLowerInvariant();
            ushort vk = lower switch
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

            if (vk != 0)
            {
                bool extended = vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2E or 0x5B;
                SendSingleKey(vk, extended);
            }
        }

        public static void SendCombo(string key, string[] modifiers)
        {
            var modVks = new System.Collections.Generic.List<ushort>();
            foreach (var m in modifiers)
            {
                switch (m.ToLowerInvariant())
                {
                    case "ctrl" or "control": modVks.Add(0x11); break;
                    case "alt": modVks.Add(0x12); break;
                    case "shift": modVks.Add(0x10); break;
                    case "win" or "windows": modVks.Add(0x5B); break;
                }
            }

            ushort mainVk = 0;
            if (key.Length == 1 && char.IsLetterOrDigit(key[0]))
            {
                mainVk = (ushort)char.ToUpper(key[0]);
            }
            else
            {
                switch (key.ToLowerInvariant())
                {
                    case "c": mainVk = 0x43; break;
                    case "v": mainVk = 0x56; break;
                    case "x": mainVk = 0x58; break;
                    case "a": mainVk = 0x41; break;
                    case "z": mainVk = 0x5A; break;
                    case "tab": mainVk = 0x09; break;
                    case "f4": mainVk = 0x73; break;
                    default: SendSpecialKey(key); return;
                }
            }

            try
            {
                // Press modifiers
                foreach (var mod in modVks)
                {
                    SendKeyRaw(mod, false);
                }

                // Press and release main key
                SendKeyRaw(mainVk, false);
                SendKeyRaw(mainVk, true);

                // Release modifiers in reverse
                for (int i = modVks.Count - 1; i >= 0; i--)
                {
                    SendKeyRaw(modVks[i], true);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("InputSimulator", $"SendCombo error: {ex.Message}");
            }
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

        private static void SendKeyRaw(ushort vk, bool keyUp)
        {
            var input = new INPUT[1];
            input[0] = new INPUT
            {
                type = INPUT_KEYBOARD,
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
                }
            };
            SendInput(1, input, Marshal.SizeOf<INPUT>());
        }
    }
}
