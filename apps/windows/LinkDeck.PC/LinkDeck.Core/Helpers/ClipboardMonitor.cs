using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers;

// Message-only STA window. Coalesce notifications while the source app owns the clipboard.
public sealed class ClipboardMonitor : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 80 };
    private readonly Action _changed;
    private readonly bool _listening;
    private uint _last;
    private int _attempts;

    public ClipboardMonitor(Action changed)
    {
        _changed = changed;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        _last = GetClipboardSequenceNumber();
        _listening = AddClipboardFormatListener(Handle);
        _timer.Tick += (_, _) => Check();
        if (!_listening)
        {
            FileLogger.Warning("Clipboard", "Listener unavailable. Checking the clipboard sequence number instead.");
            _timer.Interval = 400;
            _timer.Start();
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x031D) // WM_CLIPBOARDUPDATE
        {
            _attempts = 0;
            _timer.Start();
        }
        base.WndProc(ref message);
    }

    private void Check()
    {
        if (_listening) _timer.Stop();
        uint sequence = GetClipboardSequenceNumber();
        if (sequence == _last) return;
        try { _changed(); }
        catch (ExternalException) when (++_attempts < 4)
        {
            _timer.Start();
            return;
        }
        catch (Exception) { FileLogger.Warning("Clipboard", "Clipboard change unavailable."); }
        _attempts = 0;
        _last = sequence;
    }

    public void Dispose()
    {
        if (_listening) RemoveClipboardFormatListener(Handle);
        _timer.Dispose();
        DestroyHandle();
    }
}
