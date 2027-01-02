using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace LinkDeck.App.Forms
{
    partial class DeviceForm
    {
        private readonly IContainer components = new Container();
        private readonly TextBox txtName = new();
        private readonly TextBox txtId = new() { ReadOnly = true };
        private readonly TextBox txtFingerprint = new() { ReadOnly = true, Multiline = true };
        private readonly Label status = new() { AutoEllipsis = true };
        private readonly CheckBox trustScreen = new() { Text = "Allow screen sharing both ways without asking again" };
        private readonly CheckBox trustAudio = new() { Text = "Include PC system audio when requested during a share" };
        private readonly Label grants = new();
        private readonly Button connectionAction = new();
        private readonly Button forget = new() { Text = "Forget device" };
        private readonly Button revoke = new() { Text = "Revoke all" };
        private readonly Button save = new() { Text = "Save changes" };
        private readonly Button close = new() { Text = "Close", DialogResult = DialogResult.Cancel };
        private readonly Button clear = new() { Text = "Clear activity" };
        private readonly ListBox activity = new() { IntegralHeight = false };
        private readonly DataGridView permissions = new()
        {
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, MultiSelect = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AccessibleName = "Permissions by feature"
        };

        protected override void Dispose(bool disposing)
        {
            if (disposing) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(808, 580);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = "LinkDeck — Device privacy";
            CancelButton = close;

            void Place(Control c, int x, int y, int width, int height)
            {
                c.SetBounds(x, y, width, height);
                Controls.Add(c);
            }
            void Caption(string text, int x, int y, int width, int height) =>
                Place(new Label { Text = text, ForeColor = Color.DimGray }, x, y, width, height);

            Caption("Device name", 18, 16, 312, 19);
            Place(txtName, 18, 36, 312, 25);
            Caption("Device ID", 18, 70, 312, 19);
            Place(txtId, 18, 90, 312, 25);
            Caption("Certificate fingerprint", 18, 124, 312, 19);
            Place(txtFingerprint, 18, 144, 312, 54);
            Place(status, 18, 209, 312, 38);
            Place(connectionAction, 18, 250, 150, 32);
            Place(forget, 180, 250, 150, 32);
            Caption("Disconnect pauses automatic connections until you resume, even after restarting LinkDeck.", 18, 291, 312, 44);
            Caption("Recent activity", 18, 350, 170, 22);
            Place(clear, 210, 341, 120, 29);
            Place(activity, 18, 377, 312, 140);
            Caption("Current connection only. No message or file contents are stored here.", 18, 528, 312, 44);

            Place(grants, 351, 16, 438, 44);
            permissions.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Feature", ReadOnly = true, FillWeight = 115 });
            permissions.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Peer reports", ReadOnly = true, FillWeight = 100 });
            permissions.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Receive", FillWeight = 74 });
            permissions.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Send", FillWeight = 60 });
            foreach (DataGridViewColumn col in permissions.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
            Place(permissions, 351, 62, 438, 353);
            Place(trustScreen, 351, 421, 438, 25);
            Place(trustAudio, 351, 448, 438, 25);
            Caption("PC off means blocked globally. Checks are saved local grants. Send includes replies. Screen sharing needs both directions and separate input permission for control.", 351, 480, 438, 50);
            Place(revoke, 351, 532, 108, 32);
            Place(save, 550, 532, 124, 32);
            Place(close, 684, 532, 105, 32);
            ResumeLayout(false);
            PerformLayout();
        }
    }
}
