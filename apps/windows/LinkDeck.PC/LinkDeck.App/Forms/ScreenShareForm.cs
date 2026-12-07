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
    public sealed class ScreenShareForm : Form
    {
        private readonly ScreenSharePlugin _screenPlugin;
        private readonly DeviceConnection _connection;
        private readonly PictureBox _viewer = new();
        private readonly CheckBox _allowControl = new();
        private readonly TextBox _textToSend = new();
        private readonly Button _sendText = new();
        private readonly List<PointF> _gesture = new();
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
            _allowControl.Text = "Allow PC to control the phone";
            _allowControl.AutoSize = true;
            _allowControl.CheckedChanged += (_, _) => _screenPlugin.SetLocalInputPermission(DeviceId, _allowControl.Checked);
            toolbar.Controls.Add(_allowControl);

            var keyboardBar = new Panel { Dock = DockStyle.Bottom, Height = 82, Padding = new Padding(10, 5, 10, 5) };
            var textRow = new Panel { Dock = DockStyle.Top, Height = 34 };
            var keyRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            _sendText.Text = "Send text";
            _sendText.Dock = DockStyle.Right;
            _sendText.Width = 110;
            _sendText.Click += (_, _) => SendText();
            _textToSend.Dock = DockStyle.Fill;
            _textToSend.PlaceholderText = "Type here to send text to the phone (enable remote control first)";
            _textToSend.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendText(); }
            };
            textRow.Controls.Add(_textToSend);
            textRow.Controls.Add(_sendText);
            foreach (var key in new[] { "enter", "tab", "backspace", "escape", "left", "right" })
            {
                var button = new Button { Text = key switch { "escape" => "Esc", "backspace" => "Backspace", _ => char.ToUpperInvariant(key[0]) + key[1..] }, AutoSize = true, Height = 28, Margin = new Padding(0, 2, 6, 0) };
                button.Click += (_, _) => _screenPlugin.SendKey(DeviceId, key);
                keyRow.Controls.Add(button);
            }
            keyboardBar.Controls.Add(keyRow);
            keyboardBar.Controls.Add(textRow);

            _viewer.Dock = DockStyle.Fill;
            _viewer.BackColor = Color.Black;
            _viewer.SizeMode = PictureBoxSizeMode.Zoom;
            _viewer.MouseDown += ViewerMouseDown;
            _viewer.MouseMove += ViewerMouseMove;
            _viewer.MouseUp += ViewerMouseUp;

            Controls.Add(_viewer);
            Controls.Add(keyboardBar);
            Controls.Add(toolbar);
            _screenPlugin.FrameReceived += OnFrameReceived;
            _screenPlugin.ShareStopped += OnShareStopped;
            FormClosed += OnFormClosed;
        }

        private string DeviceId => _connection.RemoteDeviceId ?? string.Empty;

        private void OnFrameReceived(DeviceConnection connection, Bitmap frame, int sourceWidth, int sourceHeight)
        {
            if (!string.Equals(connection.RemoteDeviceId, DeviceId, StringComparison.OrdinalIgnoreCase) || IsDisposed) return;
            var copy = new Bitmap(frame);
            try
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() =>
                    {
                        var old = _viewer.Image;
                        _viewer.Image = copy;
                        old?.Dispose();
                    }));
                else copy.Dispose();
            }
            catch (InvalidOperationException) { copy.Dispose(); }
        }

        private void ViewerMouseDown(object? sender, MouseEventArgs e)
        {
            if (!_allowControl.Checked || e.Button != MouseButtons.Left) return;
            _pointerDown = true;
            _viewer.Capture = true;
            _gesture.Clear();
            AddPoint(e.Location);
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
            _screenPlugin.SendGesture(DeviceId, _gesture.ToArray());
            _gesture.Clear();
        }

        private void AddPoint(Point point)
        {
            if (_viewer.Image is not Image image || _viewer.ClientSize.Width <= 0 || _viewer.ClientSize.Height <= 0) return;
            var scale = Math.Min(_viewer.ClientSize.Width / (float)image.Width, _viewer.ClientSize.Height / (float)image.Height);
            var renderedWidth = image.Width * scale;
            var renderedHeight = image.Height * scale;
            var left = (_viewer.ClientSize.Width - renderedWidth) / 2f;
            var top = (_viewer.ClientSize.Height - renderedHeight) / 2f;
            var x = Math.Clamp((point.X - left) / renderedWidth, 0f, 1f);
            var y = Math.Clamp((point.Y - top) / renderedHeight, 0f, 1f);
            if (_gesture.Count == 0 || Math.Abs(_gesture[^1].X - x) + Math.Abs(_gesture[^1].Y - y) > 0.006f)
                _gesture.Add(new PointF(x, y));
        }

        private void SendText()
        {
            if (!_allowControl.Checked || string.IsNullOrWhiteSpace(_textToSend.Text)) return;
            _screenPlugin.SendText(DeviceId, _textToSend.Text);
            _textToSend.Clear();
            _textToSend.Focus();
        }

        private void OnShareStopped(string deviceId)
        {
            if (!string.Equals(deviceId, DeviceId, StringComparison.OrdinalIgnoreCase) || IsDisposed) return;
            _closingFromPeer = true;
            try { if (IsHandleCreated) BeginInvoke(new Action(Close)); }
            catch (InvalidOperationException) { }
        }

        private void OnFormClosed(object? sender, FormClosedEventArgs e)
        {
            _screenPlugin.FrameReceived -= OnFrameReceived;
            _screenPlugin.ShareStopped -= OnShareStopped;
            _viewer.Image?.Dispose();
            if (!_closingFromPeer) _screenPlugin.StopShare(DeviceId);
        }
    }
}
