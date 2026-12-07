using System;
using System.Windows.Forms;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    public partial class PairingForm : Form
    {
        private readonly PairingManager _pairingManager;
        private readonly string _deviceId;
        private readonly string _deviceName;
        private readonly string _code;
        private readonly System.Windows.Forms.Timer _timer;
        private int _secondsRemaining = 60;

        public bool Accepted { get; private set; } = false;

        public PairingForm(PairingManager pairingManager, string deviceId, string deviceName, string code)
        {
            InitializeComponent();
            _pairingManager = pairingManager ?? throw new ArgumentNullException(nameof(pairingManager));
            _deviceId = deviceId;
            _deviceName = deviceName;
            _code = code;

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
            _timer.Start();
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            _secondsRemaining--;
            if (_secondsRemaining <= 0)
            {
                _timer.Stop();
                _pairingManager.RejectPairing("Pairing dialog timed out");
                Close();
            }
            else
            {
                lblCountdown.Text = $"Request expires in {_secondsRemaining}s";
                progressBarCountdown.Value = Math.Clamp(_secondsRemaining, 0, 60);
            }
        }

        private void btnAccept_Click(object? sender, EventArgs e)
        {
            _timer.Stop();
            Accepted = true;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void btnReject_Click(object? sender, EventArgs e)
        {
            _timer.Stop();
            Accepted = false;
            _pairingManager.RejectPairing("User clicked reject");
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
