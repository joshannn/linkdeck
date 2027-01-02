using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LinkDeck.Core.Config;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    public partial class DeviceForm : LinkDeckForm
    {
        private readonly DeviceStore _store;
        private readonly ConnectionManager _connections;
        private readonly DiscoveryManager _discovery;
        private readonly AppSettings _settings;
        private PairedDevice _device;
        private DeviceConnection? _current;

        public DeviceForm(DeviceStore store, PairedDevice device, ConnectionManager connections,
            DiscoveryManager discovery, AppSettings settings)
        {
            InitializeComponent();
            _store = store;
            _device = device;
            _connections = connections;
            _discovery = discovery;
            _settings = settings;
            trustScreen.Checked = device.TrustedScreen;
            trustAudio.Enabled = trustScreen.Checked;
            trustAudio.Checked = device.TrustedAudio;
            trustScreen.CheckedChanged += (_, _) =>
            {
                trustAudio.Enabled = trustScreen.Checked;
                if (!trustScreen.Checked) trustAudio.Checked = false;
            };
            txtName.Text = device.DeviceName;
            txtId.Text = device.DeviceId;
            txtFingerprint.Text = device.CertFingerprint;
            foreach (var plugin in DevicePrivacy.Features)
            {
                bool enabled = GloballyEnabled(plugin);
                int i = permissions.Rows.Add(enabled ? plugin : plugin + " (PC off)", "Unknown",
                    device.EnabledPlugins.Contains(plugin, StringComparer.OrdinalIgnoreCase),
                    device.SendPlugins.Contains(plugin, StringComparer.OrdinalIgnoreCase));
                permissions.Rows[i].Tag = plugin;
            }

            connectionAction.Click += (_, _) => ChangeConnection();
            forget.Click += (_, _) => { if (ConfirmForget(this, _connections, _device)) DialogResult = DialogResult.OK; };
            clear.Click += (_, _) => { _current?.Activity.Clear(); RefreshStatus(); };
            save.Click += (_, _) => SavePermissions(false);
            revoke.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "Immediately revoke all send and receive permissions for this device? Pairing will be preserved.",
                    "Revoke all", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    SavePermissions(true);
            };
            Shown += (_, _) => RefreshStatus();
            var timer = new System.Windows.Forms.Timer(components) { Interval = 1000 };
            timer.Tick += (_, _) => RefreshStatus();
            timer.Start();
        }

        private bool GloballyEnabled(string feature) =>
            _settings.Data.EnabledPlugins.Contains(feature, StringComparer.OrdinalIgnoreCase);

        private void RefreshStatus()
        {
            var saved = _store.Get(_device.DeviceId);
            if (saved == null || saved.CertFingerprint != _device.CertFingerprint)
            {
                DialogResult = DialogResult.Cancel;
                return;
            }

            _device = _device with { ConnectionPaused = saved.ConnectionPaused };
            _connections.GetActiveConnections().TryGetValue(saved.DeviceId, out var peer);
            _current = !saved.ConnectionPaused && peer?.State == DeviceConnectionState.Paired &&
                string.Equals(peer.RemoteFingerprint, saved.CertFingerprint, StringComparison.OrdinalIgnoreCase) ? peer : null;
            string state = saved.ConnectionPaused ? "Paused" : _current == null ? "Offline" : "Connected";
            if (_current != null)
            {
                var ping = _current.RoundTripTimeMs > 0 ? $"{_current.RoundTripTimeMs} ms" : "measuring";
                state += $" · Ping {ping} · Last packet {_current.LastContactMs / 1000} s ago";
            }
            else if (!saved.ConnectionPaused)
                state += _connections.RetryPending(saved.DeviceId) ? " · Retrying automatically" : " · Waiting for discovery";
            status.Text = $"{state}\nLast connected · {DateTimeOffset.FromUnixTimeMilliseconds(saved.LastSeen).LocalDateTime:g}";
            connectionAction.Text = saved.ConnectionPaused ? "Resume" : _current == null ? "Reconnect" : "Disconnect";
            var access = DevicePrivacy.Effective(saved, _settings.Data.EnabledPlugins);
            grants.Text = $"Effective local grants · Receive {access.Receive} · Send {access.Send}\n" +
                (_current == null ? "No active connection" : "Peer reports show advertised features only");
            foreach (DataGridViewRow row in permissions.Rows)
            {
                var feature = (string)row.Tag!;
                string report = _current?.Capabilities?.Contains(feature) switch { true => "Yes", false => "No", _ => "Unknown" };
                if (!Equals(row.Cells[1].Value, report)) row.Cells[1].Value = report;
            }

            var entries = _current?.Activity.Snapshot() ?? [];
            var lines = entries.Select(e => $"{e.Timestamp:T}  {e.Feature}  {(e.Sending ? "Send" : "Receive")}  {(e.Allowed ? "allowed" : "blocked")} ×{e.Count}").ToArray();
            clear.Enabled = lines.Length != 0;
            if (lines.Length == 0) lines = ["No recent activity"];
            if (!activity.Items.Cast<string>().SequenceEqual(lines))
            {
                activity.BeginUpdate();
                activity.Items.Clear();
                activity.Items.AddRange(lines);
                activity.EndUpdate();
            }
        }

        private void ChangeConnection()
        {
            var nearby = _discovery.GetDiscoveredDevices().FirstOrDefault(d => d.DeviceId == _device.DeviceId);
            bool disconnect = _current != null;
            if (TryChange(this, () => disconnect ? _connections.PauseDevice(_device) : _connections.ReconnectDevice(_device, nearby)))
            {
                RefreshStatus();
                if (!disconnect && _current == null) status.Text = "Looking for the device on the network…";
            }
        }

        private void SavePermissions(bool revokeAll)
        {
            permissions.EndEdit();
            List<string> Checked(int column) => permissions.Rows.Cast<DataGridViewRow>()
                .Where(row => row.Cells[column].Value is true).Select(row => (string)row.Tag!).ToList();
            if (TryChange(this, () => _store.UpdatePermissions(_device, revokeAll ? _device.DeviceName : txtName.Text.Trim(),
                revokeAll ? [] : Checked(2), revokeAll ? [] : Checked(3), trustScreen.Checked, trustAudio.Checked)))
                DialogResult = DialogResult.OK;
        }

        internal static bool ConfirmForget(IWin32Window owner, ConnectionManager connections, PairedDevice device) =>
            MessageBox.Show(owner, $"Remove '{device.DeviceName}' from this PC? Pair again to reconnect.",
                "Forget device", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes &&
            TryChange(owner, () => connections.ForgetDevice(device));

        private static bool TryChange(IWin32Window owner, Func<bool> action)
        {
            try
            {
                if (action()) return true;
                MessageBox.Show(owner, "The pairing or permissions changed. Reopen this device and retry.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(owner, "Could not save this change. Check local storage and retry.");
            }
            return false;
        }
    }
}
