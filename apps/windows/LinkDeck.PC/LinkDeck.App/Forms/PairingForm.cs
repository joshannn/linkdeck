using System;
using System.Windows.Forms;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    public partial class PairingForm : LinkDeckForm
    {
        private readonly PairingRequest _request;
        private readonly Func<bool> _isCurrent;
        private readonly System.Windows.Forms.Timer _timer;

        private readonly CheckBox _screen = new() { Text = "Allow screen sharing both ways without asking again", AutoSize = true };
        public bool TrustedScreen => _screen.Checked;

        public PairingForm(PairingRequest request, Func<bool> isCurrent)
        {
            InitializeComponent();
            _screen.Location = new System.Drawing.Point(btnAccept.Left / 2, btnAccept.Top);
            int space = _screen.PreferredSize.Height + 12;
            Height += space;
            btnAccept.Top += space;
            btnReject.Top += space;
            Controls.Add(_screen);
            _request = request;
            _isCurrent = isCurrent;
            var deviceId = request.DeviceId;
            var deviceName = request.DeviceName;
            var code = request.Code;

            lblDeviceName.Text = $"Device: {deviceName} ({deviceId.Substring(0, Math.Min(8, deviceId.Length))}...)";

            // Format code as "123 456" for readability
            if (code.Length == 6)
            {
                lblCode.Text = $"{code.Substring(0, 3)} {code.Substring(3, 3)}";
            }
            else
            {
                lblCode.Text = code;
            }

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += OnTimerTick;
            UpdateCountdown();
            _timer.Start();
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            if (!_isCurrent())
            {
                Close();
                return;
            }
            UpdateCountdown();
        }

        private void UpdateCountdown()
        {
            var seconds = Math.Max(0, (int)Math.Ceiling(_request.Remaining.TotalSeconds));
            lblCountdown.Text = $"Request expires in {seconds}s";
            progressBarCountdown.Value = Math.Min(seconds, progressBarCountdown.Maximum);
        }

        private void btnAccept_Click(object? sender, EventArgs e)
        {
            _timer.Stop();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void btnReject_Click(object? sender, EventArgs e)
        {
            _timer.Stop();
            DialogResult = DialogResult.Cancel;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            base.OnFormClosing(e);
        }
    }
}
