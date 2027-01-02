using System;
using System.Drawing;
using System.Windows.Forms;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    public partial class NotificationPopup : LinkDeckForm
    {
        private readonly PhonePlugin _phonePlugin;
        private readonly DeviceConnection _source;

        public NotificationPopup(PhonePlugin phonePlugin, DeviceConnection source, string title, string subtitle, bool isCall)
        {
            InitializeComponent();
            _phonePlugin = phonePlugin ?? throw new ArgumentNullException(nameof(phonePlugin));
            _source = source;

            lblHeader.Text = isCall ? "INCOMING CALL" : "PHONE NOTIFICATION";
            lblHeader.ForeColor = isCall ? Color.FromArgb(46, 125, 50) : Color.FromArgb(25, 118, 210);
            lblTitle.Text = title;
            lblSubtitle.Text = subtitle;

            if (!isCall)
            {
                btnMute.Visible = false;
                btnReject.Visible = false;
                btnDismiss.Location = new Point(215, 90);
            }

            // Position lower-right corner of primary screen
            var workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(workingArea.Right - Width - 10, workingArea.Bottom - Height - 10);
        }

        private void btnMute_Click(object? sender, EventArgs e)
        {
            _phonePlugin.MuteCallRinger(_source);
            btnMute.Enabled = false;
        }

        private void btnReject_Click(object? sender, EventArgs e)
        {
            _phonePlugin.RejectCall(_source);
            Close();
        }

        private void btnDismiss_Click(object? sender, EventArgs e)
        {
            Close();
        }
    }
}
