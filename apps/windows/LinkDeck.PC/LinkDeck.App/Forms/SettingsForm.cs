using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using LinkDeck.Core.Config;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;
using Microsoft.Win32;

namespace LinkDeck.App.Forms
{
    public partial class SettingsForm : LinkDeckForm
    {
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppRegistryName = "LinkDeck";

        private readonly AppSettings _appSettings;
        private readonly DeviceStore _deviceStore;
        private readonly ConnectionManager _connectionManager;
        private readonly PingPlugin _pingPlugin;
        private readonly DiscoveryManager _discovery;
        private readonly PluginManager _pluginManager;

        private static readonly string[] AllPluginNames = new[]
        {
            "media", "volume", "clipboard", "power", "input", "notification",
            "file", "status", "command", "phone", "findphone", "screenshot",
            "wol", "mic", "lock", "ping", "screen"
        };

        public SettingsForm(
            AppSettings appSettings,
            DeviceStore deviceStore,
            ConnectionManager connectionManager,
            PingPlugin pingPlugin,
            PluginManager pluginManager,
            DiscoveryManager discovery)
        {
            InitializeComponent();

            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _pingPlugin = pingPlugin ?? throw new ArgumentNullException(nameof(pingPlugin));
            _pluginManager = pluginManager ?? throw new ArgumentNullException(nameof(pluginManager));

            _discovery = discovery;
            InitializeDevicesListView();
            InitializeCommandsListView();
            lvDevices.DoubleClick += (s, e) => EditSelectedDevice();
            LoadGeneralSettings();
            LoadDevices();
            LoadPlugins();
            LoadSharedFolders();
            LoadCommands();
            LoadLogs();
            LoadFirewallStatus();

            _deviceStore.DevicesChanged += OnDevicesChanged;
            _connectionManager.DeviceConnected += OnConnected;
            _connectionManager.DeviceDisconnected += OnDisconnected;
            _pingPlugin.PingCompleted += OnPingCompleted;
            FileLogger.LogAppended += OnLogAppended;
        }

        private void InitializeDevicesListView()
        {
            tabDevices.Text = "Devices & privacy";
            lvDevices.HideSelection = false;
            var privacy = new Button { Text = "Privacy center", Enabled = false, UseVisualStyleBackColor = true };
            privacy.SetBounds(btnPing.Right + 10, btnPing.Top, btnPing.Width + 30, btnPing.Height);
            privacy.Click += (_, _) => EditSelectedDevice();
            btnPing.Enabled = btnUnpair.Enabled = privacy.Enabled = false;
            lvDevices.SelectedIndexChanged += (_, _) =>
            {
                privacy.Enabled = btnUnpair.Enabled = lvDevices.SelectedItems.Count == 1;
                btnPing.Enabled = privacy.Enabled && lvDevices.SelectedItems[0].Tag is string id &&
                    _connectionManager.GetActiveConnections().ContainsKey(id);
            };
            tabDevices.Controls.Add(privacy);
            btnUnpair.Text = "Forget device";
            lvDevices.Columns.Add("Device Name", 140);
            lvDevices.Columns.Add("Status", 90);
            lvDevices.Columns.Add("Device ID", 180);
            lvDevices.Columns.Add("Last Seen", 140);
        }

        private void InitializeCommandsListView()
        {
            lvCommands.Columns.Add("Name", 150);
            lvCommands.Columns.Add("Command Line", 400);
        }

        private void LoadGeneralSettings()
        {
            txtDeviceName.Text = _appSettings.Data.DeviceName;
            txtDeviceId.Text = _appSettings.Data.DeviceId;
            txtReceiveFolder.Text = _appSettings.Data.ReceiveFolder;
            chkAutoClipboard.Checked = _appSettings.Data.AutoClipboardSync;
            chkConfirmPower.Checked = _appSettings.Data.ConfirmPowerCommands;
            chkStartWithWindows.Checked = IsStartWithWindowsEnabled();
        }

        private bool IsStartWithWindowsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false);
                return key?.GetValue(AppRegistryName) != null;
            }
            catch { return false; }
        }

        private void SetStartWithWindows(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
                if (key != null)
                {
                    if (enable)
                    {
                        var exe = Application.ExecutablePath;
                        key.SetValue(AppRegistryName, $"\"{exe}\"");
                    }
                    else
                    {
                        key.DeleteValue(AppRegistryName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("SettingsForm", $"Failed to update Windows startup registry key: {ex.Message}");
            }
        }

        private void btnSaveGeneral_Click(object? sender, EventArgs e)
        {
            _appSettings.Data.DeviceName = txtDeviceName.Text.Trim();
            _appSettings.Data.ReceiveFolder = txtReceiveFolder.Text.Trim();
            _appSettings.Data.AutoClipboardSync = chkAutoClipboard.Checked;
            _appSettings.Data.ConfirmPowerCommands = chkConfirmPower.Checked;
            _appSettings.Data.StartWithWindows = chkStartWithWindows.Checked;

            SetStartWithWindows(chkStartWithWindows.Checked);
            _appSettings.Save();

            MessageBox.Show(this, "General settings saved successfully.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void btnBrowseReceive_Click(object? sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog
            {
                SelectedPath = txtReceiveFolder.Text,
                Description = "Select Folder for Received Files"
            };
            if (fbd.ShowDialog(this) == DialogResult.OK)
            {
                txtReceiveFolder.Text = fbd.SelectedPath;
            }
        }

        // --- Devices Tab ---

        private void EditSelectedDevice()
        {
            if (lvDevices.SelectedItems.Count == 0) return;
            string? devId = lvDevices.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(devId)) return;

            var dev = _deviceStore.Get(devId);
            if (dev != null)
            {
                using var df = new DeviceForm(_deviceStore, dev, _connectionManager, _discovery, _appSettings);
                if (df.ShowDialog(this) == DialogResult.OK)
                {
                    LoadDevices();
                }
            }
        }

        internal void ShowDevices() => tabControl.SelectedTab = tabDevices;

        private void LoadDevices()
        {
            var selected = lvDevices.SelectedItems.Count == 1 ? lvDevices.SelectedItems[0].Tag as string : null;
            lvDevices.Items.Clear();
            var active = _connectionManager.GetActiveConnections();

            foreach (var d in _deviceStore.GetAll())
            {
                bool isOnline = active.ContainsKey(d.DeviceId);
                var item = new ListViewItem(d.DeviceName);
                item.SubItems.Add(d.ConnectionPaused ? "Paused" : isOnline ? "Connected" : "Offline");
                item.SubItems.Add(d.DeviceId);
                item.SubItems.Add(DateTimeOffset.FromUnixTimeMilliseconds(d.LastSeen).ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                item.Tag = d.DeviceId;
                lvDevices.Items.Add(item);
                item.Selected = selected == d.DeviceId;
            }
        }

        private void OnConnected(DeviceConnection _) => OnDevicesChanged();
        private void OnDisconnected(DeviceConnection _, string reason) => OnDevicesChanged();

        private void OnDevicesChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => { if (!IsDisposed) LoadDevices(); })); }
            catch (InvalidOperationException) { }
        }

        private void btnUnpair_Click(object? sender, EventArgs e)
        {
            if (lvDevices.SelectedItems.Count == 0) return;
            string? devId = lvDevices.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(devId)) return;

            var dev = _deviceStore.Get(devId);
            if (dev != null && DeviceForm.ConfirmForget(this, _connectionManager, dev)) LoadDevices();
        }

        private void btnPing_Click(object? sender, EventArgs e)
        {
            if (lvDevices.SelectedItems.Count == 0)
            {
                MessageBox.Show(this, "Please select a connected device to test ping.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string? devId = lvDevices.SelectedItems[0].Tag as string;
            if (!string.IsNullOrEmpty(devId))
            {
                if (_connectionManager.GetActiveConnections().ContainsKey(devId))
                {
                    _pingPlugin.SendPing(devId);
                }
                else
                {
                    MessageBox.Show(this, "Selected device is offline.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void OnPingCompleted(string deviceId, long rttMs)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => OnPingCompleted(deviceId, rttMs)));
                return;
            }

            MessageBox.Show(this, $"Ping round-trip time: {rttMs} ms", "LinkDeck Ping Test", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async void btnManualConnect_Click(object? sender, EventArgs e)
        {
            string host = txtManualHost.Text.Trim();
            if (string.IsNullOrEmpty(host))
            {
                MessageBox.Show(this, "Please enter a valid IP address.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int port = Packet.TcpPort;
            if (int.TryParse(txtManualPort.Text.Trim(), out int p) && p > 0 && p < 65536)
            {
                port = p;
            }

            btnManualConnect.Enabled = false;
            try
            {
                await _connectionManager.ConnectToDeviceAsync(host, port);
                MessageBox.Show(this, $"Connection attempt dispatched to {host}:{port}.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Connection failed: {ex.Message}", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                btnManualConnect.Enabled = true;
            }
        }

        // --- Plugins Tab ---

        private void LoadPlugins()
        {
            clbPlugins.Items.Clear();
            foreach (var p in AllPluginNames)
            {
                bool enabled = _appSettings.Data.EnabledPlugins.Contains(p, StringComparer.OrdinalIgnoreCase);
                clbPlugins.Items.Add(p, enabled);
            }
        }

        private void btnSavePlugins_Click(object? sender, EventArgs e)
        {
            var enabled = clbPlugins.CheckedItems.Cast<string>().ToList();
            _appSettings.Data.EnabledPlugins = enabled;
            _appSettings.Save();
            MessageBox.Show(this, "Plugin states saved.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // --- Shared Folders Tab ---

        private void LoadSharedFolders()
        {
            lbSharedFolders.Items.Clear();
            foreach (var f in _appSettings.Data.SharedFolders)
            {
                lbSharedFolders.Items.Add(f);
            }
        }

        private void btnAddFolder_Click(object? sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog
            {
                Description = "Select Folder to Share with Phone"
            };
            if (fbd.ShowDialog(this) == DialogResult.OK)
            {
                if (!_appSettings.Data.SharedFolders.Contains(fbd.SelectedPath, StringComparer.OrdinalIgnoreCase))
                {
                    _appSettings.Data.SharedFolders.Add(fbd.SelectedPath);
                    _appSettings.Save();
                    LoadSharedFolders();
                }
            }
        }

        private void btnRemoveFolder_Click(object? sender, EventArgs e)
        {
            if (lbSharedFolders.SelectedItem is string folder)
            {
                _appSettings.Data.SharedFolders.Remove(folder);
                _appSettings.Save();
                LoadSharedFolders();
            }
        }

        // --- Custom Commands Tab ---

        private void LoadCommands()
        {
            lvCommands.Items.Clear();
            foreach (var cmd in _appSettings.Data.UserCommands)
            {
                var item = new ListViewItem(cmd.Name);
                item.SubItems.Add(cmd.Command);
                item.Tag = cmd.Id;
                lvCommands.Items.Add(item);
            }
        }

        private void btnAddCommand_Click(object? sender, EventArgs e)
        {
            using var cmdForm = new CommandsForm();
            if (cmdForm.ShowDialog(this) == DialogResult.OK)
            {
                _appSettings.Data.UserCommands.Add(new UserCommand
                {
                    Name = cmdForm.CommandName,
                    Command = cmdForm.CommandLine
                });
                _appSettings.Save();
                LoadCommands();
            }
        }

        private void btnDeleteCommand_Click(object? sender, EventArgs e)
        {
            if (lvCommands.SelectedItems.Count == 0) return;
            string? id = lvCommands.SelectedItems[0].Tag as string;
            if (!string.IsNullOrEmpty(id))
            {
                _appSettings.Data.UserCommands.RemoveAll(c => c.Id == id);
                _appSettings.Save();
                LoadCommands();
            }
        }

        // --- Logs Tab ---

        private void LoadLogs()
        {
            var sb = new StringBuilder();
            foreach (var entry in FileLogger.GetRecentEntries())
            {
                sb.AppendLine(entry.ToString());
            }
            txtLogs.Text = sb.ToString();
            txtLogs.SelectionStart = txtLogs.TextLength;
            txtLogs.ScrollToCaret();
        }

        private void OnLogAppended(LogEntry entry)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => OnLogAppended(entry)));
                return;
            }

            if (!IsDisposed && txtLogs != null)
            {
                txtLogs.AppendText(entry.ToString() + Environment.NewLine);
            }
        }

        private void btnRefreshLogs_Click(object? sender, EventArgs e) => LoadLogs();

        private void btnClearLogs_Click(object? sender, EventArgs e)
        {
            txtLogs.Clear();
        }

        // --- Firewall Tab ---

        private void LoadFirewallStatus()
        {
            bool active = FirewallHelper.IsRuleConfigured();
            lblFirewallStatus.Text = active ? "Firewall Status: Rules Configured (Traffic Allowed)" : "Firewall Status: Rules NOT Configured";
            lblFirewallStatus.ForeColor = active ? System.Drawing.Color.FromArgb(46, 125, 50) : System.Drawing.Color.FromArgb(198, 40, 40);
            txtFirewallCommands.Text = FirewallHelper.GetAddRulesScript();
        }

        private void btnAddFirewallRules_Click(object? sender, EventArgs e)
        {
            bool added = FirewallHelper.TryAddFirewallRules();
            if (added)
            {
                MessageBox.Show(this, "Firewall rules successfully applied.", "Firewall Configuration", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            LoadFirewallStatus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _deviceStore.DevicesChanged -= OnDevicesChanged;
            _connectionManager.DeviceConnected -= OnConnected;
            _connectionManager.DeviceDisconnected -= OnDisconnected;
            _pingPlugin.PingCompleted -= OnPingCompleted;
            FileLogger.LogAppended -= OnLogAppended;
            base.OnFormClosing(e);
        }
    }
}
