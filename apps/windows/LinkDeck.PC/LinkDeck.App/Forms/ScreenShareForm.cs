using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    /// <summary>Viewer for a phone screen shared to the paired Windows host.</summary>
    public sealed class ScreenShareForm : LinkDeckForm
    {
        private readonly ScreenSharePlugin _screenPlugin;
        private readonly DeviceConnection _connection;
        private readonly PictureBox _viewer = new();
        private readonly CheckBox _allowControl = new();
        private readonly List<PointF> _gesture = new();
        private readonly object _frames = new();
        private Bitmap? _pending;
        private bool _closed;
        private readonly System.Windows.Forms.Timer _movement = new() { Interval = 25 };
        private long _downTime, _lastSent;
        private long _rateStart = Environment.TickCount64;
        private int _presented;
        private PointF _sentPoint;
        private Size _dragFrame;
        private string? _streamId;
        private bool _pointerDown;
        private bool _closingFromPeer;

        public ScreenShareForm(ScreenSharePlugin screenPlugin, DeviceConnection connection)
        {
            _screenPlugin = screenPlugin;
            _connection = connection;
            Text = $"LinkDeck — {connection.RemoteDeviceName ?? "Phone"} screen";
            Width = 1100;
            Height = 760;
            MinimumSize = new Size(700, 500);
            StartPosition = FormStartPosition.CenterScreen;

            var toolbar = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(12, 8, 12, 4) };
            _allowControl.Text = "Allow PC touch on the phone";
            _allowControl.AutoSize = true;
            _allowControl.CheckedChanged += (_, _) =>
            {
                CancelDrag();
                _screenPlugin.SetLocalInputPermission(_connection, _allowControl.Checked);
            };
            _movement.Tick += (_, _) =>
            {
                if (!_pointerDown || _streamId == null) return;
                var point = _gesture[^1];
                if (point == _sentPoint && Environment.TickCount64 - _lastSent < 400) return;
                if (!_screenPlugin.SendPointer(_connection, _streamId, "move", point, _dragFrame)) { CancelDrag(); return; }
                _sentPoint = point;
                _lastSent = Environment.TickCount64;
            };
            toolbar.Controls.Add(_allowControl);

            _viewer.Dock = DockStyle.Fill;
            _viewer.BackColor = Color.Black;
            _viewer.SizeMode = PictureBoxSizeMode.Zoom;
            _viewer.MouseDown += ViewerMouseDown;
            _viewer.MouseMove += ViewerMouseMove;
            _viewer.MouseUp += ViewerMouseUp;
            _viewer.MouseCaptureChanged += (_, _) => { if (!_viewer.Capture) CancelDrag(); };
            _viewer.Resize += (_, _) => CancelDrag();
            Deactivate += (_, _) => CancelDrag();

            Controls.Add(_viewer);
            Controls.Add(toolbar);
            _screenPlugin.FrameReceived += OnFrameReceived;
            _screenPlugin.ShareStopped += OnShareStopped;
            FormClosed += OnFormClosed;
        }



        private void OnFrameReceived(DeviceConnection connection, Bitmap frame, int sourceWidth, int sourceHeight)
        {
            if (!ReferenceEquals(connection, _connection) || IsDisposed) return;
            lock (_frames)
            {
                if (_closed || !IsHandleCreated) return;
                bool schedule = _pending == null;
                _pending?.Dispose();
                _pending = new Bitmap(frame);
                if (!schedule) return;
                try { BeginInvoke(new Action(Present)); }
                catch (InvalidOperationException) { _pending.Dispose(); _pending = null; }
            }
        }

        private void Present()
        {
            Bitmap? next;
            lock (_frames) { next = _pending; _pending = null; }
            if (next == null) return;
            var old = _viewer.Image;
            if (old?.Size != next.Size) CancelDrag();
            _viewer.Image = next;
            _presented++;
            var now = Environment.TickCount64;
            if (now - _rateStart >= 1000)
            {
                Text = $"LinkDeck — {_connection.RemoteDeviceName} · {next.Width} × {next.Height} · {1000L * _presented / (now - _rateStart)} fps";
                if (_screenPlugin.PhoneSound(_connection) is string sound) Text += $" · {sound}";
                _rateStart = now;
                _presented = 0;
            }
            old?.Dispose();
        }

        private void CancelDrag()
        {
            if (!_pointerDown) return;
            _pointerDown = false;
            _movement.Stop();
            if (_streamId != null) _screenPlugin.SendPointer(_connection, _streamId, "cancel", _sentPoint, _dragFrame);
            _streamId = null;
            _viewer.Capture = false;
        }

        private void ViewerMouseDown(object? sender, MouseEventArgs e)
        {
            if (!_allowControl.Checked || e.Button != MouseButtons.Left) return;
            if (_pointerDown || _viewer.Image == null) return;
            _dragFrame = _viewer.Image.Size;
            _gesture.Clear();
            AddPoint(e.Location);
            if (_gesture.Count == 0) return;
            _downTime = Environment.TickCount64;
            _streamId = _screenPlugin.PhonePointerSession(_connection);
            if (_streamId != null)
            {
                _sentPoint = _gesture[0];
                _lastSent = _downTime;
                if (!_screenPlugin.SendPointer(_connection, _streamId, "down", _sentPoint, _dragFrame)) return;
                _movement.Start();
            }
            _pointerDown = true;
            _viewer.Capture = true;
        }

        private void ViewerMouseMove(object? sender, MouseEventArgs e)
        {
            if (_pointerDown) AddPoint(e.Location);
        }

        private void ViewerMouseUp(object? sender, MouseEventArgs e)
        {
            if (!_pointerDown || e.Button != MouseButtons.Left) return;
            AddPoint(e.Location);
            _pointerDown = false;
            _viewer.Capture = false;
            _movement.Stop();
            if (_streamId != null) _screenPlugin.SendPointer(_connection, _streamId, "up", _gesture[^1], _dragFrame);
            else _screenPlugin.SendGesture(_connection, _gesture.ToArray(), (int)Math.Min(3000, Environment.TickCount64 - _downTime));
            _gesture.Clear();
        }

        private void AddPoint(Point point)
        {
            if (_viewer.Image is not Image image || _viewer.ClientSize.Width <= 0 || _viewer.ClientSize.Height <= 0) return;
            var normalized = MirrorGeometry.Normalize(_viewer.ClientSize, image.Size, point, _pointerDown);
            if (normalized is not PointF p) return;
            if (_pointerDown && _streamId != null) { _gesture[0] = p; return; }
            if (_gesture.Count == 512) for (int i = 509; i > 0; i -= 2) _gesture.RemoveAt(i);
            if (_gesture.Count == 0 || _gesture[^1] != p) _gesture.Add(p);
        }

        private void OnShareStopped(DeviceConnection connection)
        {
            if (!ReferenceEquals(connection, _connection) || IsDisposed) return;
            _closingFromPeer = true;
            try { if (IsHandleCreated) BeginInvoke(new Action(Close)); }
            catch (InvalidOperationException) { }
        }

        private void OnFormClosed(object? sender, FormClosedEventArgs e)
        {
            CancelDrag();
            _movement.Dispose();
            _screenPlugin.FrameReceived -= OnFrameReceived;
            _screenPlugin.ShareStopped -= OnShareStopped;
            lock (_frames) { _closed = true; _pending?.Dispose(); _pending = null; }
            _viewer.Image?.Dispose();
            if (!_closingFromPeer) _screenPlugin.StopShare(_connection);
        }
    }
}
