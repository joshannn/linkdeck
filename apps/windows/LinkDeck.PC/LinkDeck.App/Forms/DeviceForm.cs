using System;
using System.Linq;
using System.Windows.Forms;
using LinkDeck.Core.Config;

namespace LinkDeck.App.Forms
{
    public partial class DeviceForm : Form
    {
        private readonly DeviceStore _deviceStore;
        private readonly PairedDevice _device;

        private static readonly string[] AllPluginNames = new[]
        {
            "media", "volume", "clipboard", "power", "input", "notification",
            "file", "status", "command", "phone", "findphone", "screenshot",
            "wol", "mic", "lock", "ping", "screen"
        };

        public DeviceForm(DeviceStore deviceStore, PairedDevice device)
        {
            InitializeComponent();
            _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
            _device = device ?? throw new ArgumentNullException(nameof(device));

            txtName.Text = _device.DeviceName;
            txtId.Text = _device.DeviceId;
            txtFingerprint.Text = _device.CertFingerprint;

            foreach (var plugin in AllPluginNames)
            {
                bool isEnabled = _device.EnabledPlugins.Count == 0 || _device.EnabledPlugins.Contains(plugin, StringComparer.OrdinalIgnoreCase);
                clbPlugins.Items.Add(plugin, isEnabled);
            }
        }

        private void btnSave_Click(object? sender, EventArgs e)
        {
            var enabledPlugins = clbPlugins.CheckedItems.Cast<string>().ToList();
            var updated = _device with
            {
                DeviceName = txtName.Text.Trim(),
                EnabledPlugins = enabledPlugins
            };

            _deviceStore.SaveDevice(updated);
            DialogResult = DialogResult.OK;
            Close();
        }

        private void btnClose_Click(object? sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }
}
