using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    /// <summary>
    /// Manages system-wide global hotkeys with conflict detection and Win32 message loop dispatching.
    /// </summary>
    public class GlobalHotkeyManager : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;

        public const int MOD_ALT = 0x0001;
        public const int MOD_CONTROL = 0x0002;
        public const int MOD_SHIFT = 0x0004;
        public const int MOD_WIN = 0x0008;
        public const int MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private class MessageReceiverWindow : Form
        {
            private readonly Action<int> _onHotKey;

            public MessageReceiverWindow(Action<int> onHotKey)
            {
                _onHotKey = onHotKey;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                WindowState = FormWindowState.Minimized;
            }

            protected override void SetVisibleCore(bool value) => base.SetVisibleCore(false);

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_HOTKEY)
                {
                    int id = m.WParam.ToInt32();
                    _onHotKey(id);
                }
                base.WndProc(ref m);
            }
        }

        private readonly MessageReceiverWindow _window;
        private readonly ConcurrentDictionary<int, Action> _hotkeyActions = new();
        private int _currentId = 100;

        public GlobalHotkeyManager()
        {
            _window = new MessageReceiverWindow(OnHotKeyPressed);
            _window.CreateControl();
        }

        private void OnHotKeyPressed(int id)
        {
            if (_hotkeyActions.TryGetValue(id, out var action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    FileLogger.Error("GlobalHotkeyManager", $"Error executing hotkey action for ID {id}", ex);
                }
            }
        }

        public bool RegisterHotkey(uint modifiers, uint vk, Action action, out int hotkeyId)
        {
            hotkeyId = System.Threading.Interlocked.Increment(ref _currentId);
            bool success = RegisterHotKey(_window.Handle, hotkeyId, modifiers | MOD_NOREPEAT, vk);

            if (success)
            {
                _hotkeyActions[hotkeyId] = action;
                FileLogger.Debug("GlobalHotkeyManager", $"Registered hotkey ID {hotkeyId} (mod: {modifiers}, vk: {vk})");
                return true;
            }

            int error = Marshal.GetLastWin32Error();
            FileLogger.Warning("GlobalHotkeyManager", $"Failed to register hotkey (mod: {modifiers}, vk: {vk}). Error code: {error} (possible conflict)");
            return false;
        }

        public void UnregisterHotkey(int hotkeyId)
        {
            if (_hotkeyActions.TryRemove(hotkeyId, out _))
            {
                UnregisterHotKey(_window.Handle, hotkeyId);
            }
        }

        public void UnregisterAll()
        {
            foreach (var id in _hotkeyActions.Keys)
            {
                UnregisterHotKey(_window.Handle, id);
            }
            _hotkeyActions.Clear();
        }

        public void Dispose()
        {
            UnregisterAll();
            _window.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
