using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using LinkDeck.App.Forms;
using LinkDeck.Core.Config;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App
{
    /// <summary>
    /// Root application context managing the Windows system tray lifecycle,
    /// notification icon states, context menus, global hotkeys, and core plugin services.
    /// </summary>
    public class TrayApplicationContext : ApplicationContext
    {
        private readonly SynchronizationContext _uiSyncContext;
        private readonly NotifyIcon _notifyIcon;
        private readonly ConnectionAlerts _connectionAlerts = new();
        private readonly ContextMenuStrip _contextMenu;

        private readonly AppSettings _appSettings;
        private readonly DeviceStore _deviceStore;
        private readonly CertificateManager _certificateManager;
        private readonly TlsManager _tlsManager;
        private readonly PairingManager _pairingManager;
        private readonly FileTransferManager _fileTransferManager;
        private readonly ConnectionManager _connectionManager;
        private readonly DiscoveryManager _discoveryManager;
        private readonly AudioManager _audioManager;
        private readonly BrowserMediaBridge _browserMediaBridge;
        private readonly MediaSessionManager _mediaSessionManager;
        private readonly GlobalHotkeyManager _hotkeyManager;
        private readonly PluginManager _pluginManager;

        // Plugins
        private readonly MediaPlugin _mediaPlugin;
        private readonly VolumePlugin _volumePlugin;
        private readonly ClipboardPlugin _clipboardPlugin;
        private readonly ClipboardMonitor _clipboardMonitor;
        private readonly PowerPlugin _powerPlugin;
        private readonly InputPlugin _inputPlugin;
        private readonly NotificationPlugin _notificationPlugin;
        private readonly FilePlugin _filePlugin;
        private readonly StatusPlugin _statusPlugin;
        private readonly CommandPlugin _commandPlugin;
        private readonly PhonePlugin _phonePlugin;
        private readonly FindPhonePlugin _findPhonePlugin;
        private readonly ScreenshotPlugin _screenshotPlugin;
        private readonly ScreenSharePlugin _screenSharePlugin;
        private readonly WolPlugin _wolPlugin;
        private readonly MicPlugin _micPlugin;
        private readonly LockPlugin _lockPlugin;
        private readonly PingPlugin _pingPlugin;

        private SettingsForm? _settingsForm;
        private MediaFlyout? _mediaFlyout;
        private PairingForm? _activePairingForm;

        private Icon _iconConnected = SystemIcons.Application;
        private Icon _iconDisconnected = SystemIcons.Information;
        private Icon _iconPairing = SystemIcons.Question;

        public TrayApplicationContext()
        {
            _uiSyncContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            FileLogger.Info("TrayApp", "Starting LinkDeck Windows application");

            // 1. Initialize configuration and stores
            _appSettings = new AppSettings();
            _deviceStore = new DeviceStore();

            // 2. Security and certificates
            _certificateManager = new CertificateManager();
            var localCert = _certificateManager.GetOrCreateCertificate(_appSettings.Data.DeviceId);
            _tlsManager = new TlsManager(localCert);

            // 3. Pairing and File Transfer managers
            _pairingManager = new PairingManager(_deviceStore);
            _fileTransferManager = new FileTransferManager(_tlsManager, _appSettings.Data.ReceiveFolder);

            void PruneTransfers() => _fileTransferManager.PrunePartials(_deviceStore.GetAll()
                .Where(device => device.EnabledPlugins.Contains("file", StringComparer.OrdinalIgnoreCase))
                .Select(device => device.DeviceId));
            _deviceStore.DevicesChanged += PruneTransfers;
            PruneTransfers();

            // 4. Central connection and discovery coordinators
            _connectionManager = new ConnectionManager(_tlsManager, _pairingManager, _appSettings);
            _discoveryManager = new DiscoveryManager(
                _appSettings.Data.DeviceId,
                _appSettings.Data.DeviceName,
                _appSettings.Data.EnabledPlugins
            );

            // 5. System helpers
            _audioManager = new AudioManager();
            _browserMediaBridge = new BrowserMediaBridge();
            _mediaSessionManager = new MediaSessionManager(_browserMediaBridge);
            _hotkeyManager = new GlobalHotkeyManager();

            // 6. Instantiate all 16 feature plugins
            _mediaPlugin = new MediaPlugin(_mediaSessionManager, _connectionManager, _fileTransferManager);
            _volumePlugin = new VolumePlugin(_audioManager, _connectionManager);
            _clipboardPlugin = new ClipboardPlugin(_appSettings, _connectionManager, _fileTransferManager);
            _clipboardMonitor = new ClipboardMonitor(_clipboardPlugin.ClipboardChanged);
            _powerPlugin = new PowerPlugin(_appSettings);
            _inputPlugin = new InputPlugin();
            _notificationPlugin = new NotificationPlugin(_connectionManager);
            _filePlugin = new FilePlugin(_appSettings, _connectionManager, _fileTransferManager);
            _statusPlugin = new StatusPlugin(_connectionManager, _audioManager);
            _commandPlugin = new CommandPlugin(_appSettings);
            _phonePlugin = new PhonePlugin();
            _findPhonePlugin = new FindPhonePlugin();
            _screenshotPlugin = new ScreenshotPlugin(_fileTransferManager);
            _screenSharePlugin = new ScreenSharePlugin(_tlsManager);
            _wolPlugin = new WolPlugin();
            _micPlugin = new MicPlugin(_audioManager, _connectionManager);
            _lockPlugin = new LockPlugin(_connectionManager);
            _pingPlugin = new PingPlugin(_connectionManager);

            // 7. Register plugins in PluginManager
            _pluginManager = new PluginManager();
            _pluginManager.RegisterPlugin(_mediaPlugin);
            _pluginManager.RegisterPlugin(_volumePlugin);
            _pluginManager.RegisterPlugin(_clipboardPlugin);
            _pluginManager.RegisterPlugin(_powerPlugin);
            _pluginManager.RegisterPlugin(_inputPlugin);
            _pluginManager.RegisterPlugin(_notificationPlugin);
            _pluginManager.RegisterPlugin(_filePlugin);
            _pluginManager.RegisterPlugin(_statusPlugin);
            _pluginManager.RegisterPlugin(_commandPlugin);
            _pluginManager.RegisterPlugin(_phonePlugin);
            _pluginManager.RegisterPlugin(_findPhonePlugin);
            _pluginManager.RegisterPlugin(_screenshotPlugin);
            _pluginManager.RegisterPlugin(_screenSharePlugin);
            _pluginManager.RegisterPlugin(_wolPlugin);
            _pluginManager.RegisterPlugin(_micPlugin);
            _pluginManager.RegisterPlugin(_lockPlugin);
            _pluginManager.RegisterPlugin(_pingPlugin);

            // Route packets from ConnectionManager to PluginManager
            _connectionManager.PacketReceived += (conn, packet) =>
            {
                _ = _pluginManager.RoutePacketAsync(conn, packet);
            };

            // 8. Load tray icons
            LoadIcons();

            // 9. Build context menu and NotifyIcon
            _contextMenu = BuildContextMenu();
            _notifyIcon = new NotifyIcon
            {
                Icon = _iconDisconnected,
                ContextMenuStrip = _contextMenu,
                Text = "LinkDeck - Disconnected",
                Visible = true
            };
            _notifyIcon.DoubleClick += (s, e) => ShowSettings();

            // 10. Wire events
            WireEvents();

            // 11. Start services asynchronously
            StartServicesAsync();
        }

        private void LoadIcons()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                var resDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources");

                string pathConn = Path.Combine(resDir, "tray_connected.ico");
                string pathDisc = Path.Combine(resDir, "tray_disconnected.ico");
                string pathPair = Path.Combine(resDir, "tray_pairing.ico");

                _iconConnected = File.Exists(pathConn) ? new Icon(pathConn) : SystemIcons.Application;
                _iconDisconnected = File.Exists(pathDisc) ? new Icon(pathDisc) : SystemIcons.Information;
                _iconPairing = File.Exists(pathPair) ? new Icon(pathPair) : SystemIcons.Question;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("TrayApp", $"Error loading custom icons: {ex.Message}");
                _iconConnected = SystemIcons.Application;
                _iconDisconnected = SystemIcons.Information;
                _iconPairing = SystemIcons.Question;
            }
        }


        private ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip();

            var statusItem = new ToolStripMenuItem("LinkDeck: Disconnected") { Enabled = false };
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());

            var mediaItem = new ToolStripMenuItem("Phone Media Controller...", null, (s, e) => ShowMediaFlyout());
            menu.Items.Add(mediaItem);

            var phoneDataItem = new ToolStripMenuItem("Phone Call History & Messages...", null, (s, e) => ShowPhoneData());
            menu.Items.Add(phoneDataItem);

            var windowsNotificationsItem = new ToolStripMenuItem("Enable Windows notifications on Android...", null, async (s, e) =>
            {
                var result = await _notificationPlugin.RequestWindowsNotificationAccessAsync();
                MessageBox.Show(result, "LinkDeck Windows notifications", MessageBoxButtons.OK,
                    result.StartsWith("Windows notification access is enabled", StringComparison.Ordinal)
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning);
            });
            menu.Items.Add(windowsNotificationsItem);

            menu.Items.Add("Find My Phone", null, (_, _) => FindMyPhone(true));
            menu.Items.Add("Stop Phone Ring", null, (_, _) => FindMyPhone(false));
            menu.Items.Add("Stop PC Ring", null, (_, _) => _findPhonePlugin.StopLocal());

            var sendClipItem = new ToolStripMenuItem("Send Clipboard to Phone", null, (s, e) => SendClipboardToPhone());
            menu.Items.Add(sendClipItem);

            var getClipItem = new ToolStripMenuItem("Get Phone Clipboard", null, (s, e) => GetPhoneClipboard());
            menu.Items.Add(getClipItem);
            menu.Items.Add("Clipboard History...", null, (_, _) =>
            {
                using var history = new ClipboardHistoryForm(_deviceStore, _clipboardPlugin);
                history.ShowDialog();
            });

            var sendFileItem = new ToolStripMenuItem("Send File to Phone...", null, (s, e) => SendFileToPhone());
            menu.Items.Add(sendFileItem);

            var muteMicItem = new ToolStripMenuItem("Toggle Microphone Mute", null, (s, e) => _micPlugin.ToggleMic());
            menu.Items.Add(muteMicItem);

            var browserMediaItem = new ToolStripMenuItem("Browser Media Extension Setup...", null, (s, e) => ShowBrowserMediaSetup());
            menu.Items.Add(browserMediaItem);

            menu.Items.Add(new ToolStripSeparator());

            var settingsItem = new ToolStripMenuItem("Settings...", null, (s, e) => ShowSettings());
            settingsItem.Font = new Font(settingsItem.Font, FontStyle.Bold);
            menu.Items.Add(settingsItem);

            var exitItem = new ToolStripMenuItem("Exit LinkDeck", null, (s, e) => ExitApp());
            menu.Items.Add(exitItem);

            return menu;
        }

        private void PostToUi(Action action)
        {
            _uiSyncContext.Post(_ =>
            {
                try { action(); }
                catch (Exception ex) { FileLogger.Warning("TrayApp", $"UI callback error: {ex.Message}"); }
            }, null);
        }

        private void WireEvents()
        {
            _screenSharePlugin.IncomingShareRequested += (connection, direction, port, sourceWidth, sourceHeight) =>
            {
                PostToUi(() => HandleScreenShareRequest(connection, direction, port, sourceWidth, sourceHeight));
            };

            _findPhonePlugin.PcRinging += () => PostToUi(() =>
                _notifyIcon.ShowBalloonTip(3000, "Find PC", "Use Stop PC Ring in the LinkDeck tray menu to silence.", ToolTipIcon.Info));
            _connectionManager.DeviceConnected += _ => PostToUi(RefreshConnections);
            _connectionManager.DeviceDisconnected += (_, _) => PostToUi(RefreshConnections);

            _discoveryManager.DeviceDiscovered += dev =>
            {
                var paired = _pairingManager.GetPairedDevice(dev.DeviceId);
                if (paired?.ConnectionPaused == false && !_connectionManager.GetActiveConnections().ContainsKey(dev.DeviceId))
                {
                    _ = _connectionManager.ConnectToDeviceAsync(dev.Host, dev.Port, paired.CertFingerprint);
                }
            };

            _connectionManager.PairingRequested += request =>
            {
                PostToUi(() => ShowPairingDialog(request));
            };

            _phonePlugin.IncomingCallChanged += (source, call) =>
            {
                if (call != null && call.EventState == "ringing")
                {
                    PostToUi(() =>
                    {
                        if (!PhonePlugin.CanReceive(source)) return;
                        var popup = new NotificationPopup(_phonePlugin, source, call.Name, call.Number, isCall: true);
                        popup.Show();
                    });
                }
            };

            _filePlugin.FileReceived += (fileName, path) =>
            {
                PostToUi(() => _notifyIcon.ShowBalloonTip(4000, "File Received", $"{fileName} saved to {path}", ToolTipIcon.Info));
            };

            _powerPlugin.PowerCommandReceived += (action, delay) =>
            {
                PostToUi(() => _notifyIcon.ShowBalloonTip(5000, "Power Command Warning", $"Remote command '{action}' will execute in {delay} seconds. Double-click tray to cancel.", ToolTipIcon.Warning));
            };

            // Register global hotkeys if configured
            SetupHotkeys();
        }

        private void HandleScreenShareRequest(DeviceConnection connection, string direction, int port, int sourceWidth, int sourceHeight)
        {
            if (!ScreenSharePlugin.CanShare(connection)) return;
            if (direction == "pc_to_phone")
            {
                var result = MessageBox.Show(
                    $"{connection.RemoteDeviceName ?? "A paired phone"} wants to view and control this PC screen. Allow this session?",
                    "LinkDeck Screen Share",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (result == DialogResult.Yes)
                {
                    if (!ScreenSharePlugin.CanShare(connection)) return;
                    try { _screenSharePlugin.AcceptPcShare(connection, port, allowPhoneInput: true); }
                    catch (Exception ex)
                    {
                        FileLogger.Warning("ScreenShare", $"Screen request ended: {ex.Message}");
                        _screenSharePlugin.RejectShare(connection);
                    }
                }
                else
                    _screenSharePlugin.RejectShare(connection);
                return;
            }

            if (direction == "phone_to_pc")
            {
                var result = MessageBox.Show(
                    $"{connection.RemoteDeviceName ?? "A paired phone"} wants to share its screen with this PC. Allow viewing? Remote control stays off until enabled in the viewer and on the phone.",
                    "LinkDeck Screen Share",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (result != DialogResult.Yes)
                {
                    _screenSharePlugin.RejectShare(connection);
                    return;
                }

                try
                {
                    _screenSharePlugin.AcceptPhoneShare(connection, sourceWidth, sourceHeight);
                    var viewer = new ScreenShareForm(_screenSharePlugin, connection);
                    viewer.Show();
                }
                catch (Exception ex)
                {
                    FileLogger.Error("ScreenShare", "Could not open the phone screen viewer", ex);
                    MessageBox.Show(this.MainForm, $"Could not start screen sharing: {ex.Message}", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    _screenSharePlugin.RejectShare(connection, "Could not start the viewer");
                }
                return;
            }

            _screenSharePlugin.RejectShare(connection, "Unknown screen-sharing direction");
        }

        private void SetupHotkeys()
        {
            try
            {
                // Play/Pause: Ctrl + Alt + Space
                _hotkeyManager.RegisterHotkey(
                    GlobalHotkeyManager.MOD_CONTROL | GlobalHotkeyManager.MOD_ALT,
                    0x20, // VK_SPACE
                    () =>
                    {
                        var devId = _connectionManager.GetActiveConnections().Keys.FirstOrDefault();
                        if (devId != null)
                        {
                            bool playing = _mediaPlugin.LastPhoneMediaState?.IsPlaying ?? false;
                            _mediaPlugin.SendCommandToPhone(devId, playing ? "pause" : "play");
                        }
                    },
                    out _
                );

                // Mic mute: Ctrl + Alt + M
                _hotkeyManager.RegisterHotkey(
                    GlobalHotkeyManager.MOD_CONTROL | GlobalHotkeyManager.MOD_ALT,
                    0x4D, // VK_M
                    () => _micPlugin.ToggleMic(),
                    out _
                );
            }
            catch (Exception ex)
            {
                FileLogger.Warning("TrayApp", $"Hotkey registration error: {ex.Message}");
            }
        }

        private async void StartServicesAsync()
        {
            try
            {
                try
                {
                    await _browserMediaBridge.StartAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    FileLogger.Warning("TrayApp", "Browser media bridge could not start; native PC media remains available.", ex);
                }
                await _mediaSessionManager.InitializeAsync().ConfigureAwait(false);
                await _pluginManager.InitializeAllAsync().ConfigureAwait(false);
                _connectionManager.Start();
                _discoveryManager.Start();
                FileLogger.Info("TrayApp", "All background services started successfully");
            }
            catch (Exception ex)
            {
                FileLogger.Error("TrayApp", "Failed to start services", ex);
            }
        }

        private void RefreshConnections()
        {
            UpdateTrayStatus();
            var active = _connectionManager.GetActiveConnections();
            foreach (var id in _connectionAlerts.Refresh(active.Keys))
            {
                if (active.TryGetValue(id, out var conn) && conn.State == DeviceConnectionState.Paired)
                    _notifyIcon.ShowBalloonTip(3000, "LinkDeck Connected", $"Connected to {conn.RemoteDeviceName ?? "Phone"}", ToolTipIcon.Info);
            }
        }

        private void UpdateTrayStatus()
        {
            var active = _connectionManager.GetActiveConnections();
            if (active.Values.FirstOrDefault() is { } firstDev)
            {
                string name = firstDev.RemoteDeviceName ?? "Phone";
                _notifyIcon.Icon = _iconConnected;
                _notifyIcon.Text = $"LinkDeck - Connected: {name}";
                _contextMenu.Items[0].Text = $"Connected: {name}";
            }
            else
            {
                _notifyIcon.Icon = _iconDisconnected;
                _notifyIcon.Text = "LinkDeck - Disconnected";
                _contextMenu.Items[0].Text = "LinkDeck: No device connected";
            }
        }

        private void ShowPairingDialog(PairingRequest request)
        {
            if (!_connectionManager.IsCurrentRequest(request)) return;
            _notifyIcon.Icon = _iconPairing;
            _activePairingForm?.Close();
            using var dialog = new PairingForm(request, () => _connectionManager.IsCurrentRequest(request));
            _activePairingForm = dialog;

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                if (!_connectionManager.AcceptPairing(request))
                    _notifyIcon.ShowBalloonTip(3000, "Pairing expired", "Start pairing again on your phone.", ToolTipIcon.Warning);
            }
            else
            {
                _connectionManager.RejectPairing(request, "Pairing declined or expired");
            }

            if (ReferenceEquals(_activePairingForm, dialog)) _activePairingForm = null;
            UpdateTrayStatus();
        }

        private void ShowSettings()
        {
            if (_settingsForm == null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(
                    _appSettings,
                    _deviceStore,
                    _connectionManager,
                    _pingPlugin,
                    _pluginManager,
                    _discoveryManager
                );
            }
            _settingsForm.Show();
            _settingsForm.BringToFront();
        }

        private void ShowMediaFlyout()
        {
            string? devId = _connectionManager.GetActiveConnections().Keys.FirstOrDefault();
            if (_mediaFlyout == null || _mediaFlyout.IsDisposed)
            {
                _mediaFlyout = new MediaFlyout(_mediaPlugin, _volumePlugin, devId);
            }
            _mediaFlyout.Show();
            _mediaFlyout.BringToFront();
        }

        private void ShowPhoneData()
        {
            var active = _connectionManager.GetActiveConnections().FirstOrDefault();
            if (active.Value == null)
            {
                MessageBox.Show("No phone is currently connected.", "Phone Data", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var form = new PhoneDataForm(
                _phonePlugin,
                active.Value,
                active.Value.RemoteDeviceName ?? "Phone");
            form.ShowDialog();
        }

        private void ShowBrowserMediaSetup()
        {
            if (string.IsNullOrEmpty(_browserMediaBridge.SetupToken))
            {
                MessageBox.Show("The browser media bridge has not initialized yet. Try again in a moment.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string extensionFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "browser-extension");
            using var form = new BrowserMediaSetupForm(_browserMediaBridge.SetupToken, extensionFolder);
            form.ShowDialog();
        }

        private void FindMyPhone(bool start) => WithPhoneTarget(peer =>
        {
            if (!FindPhonePlugin.RingPhone(peer, start))
                _notifyIcon.ShowBalloonTip(2000, "Find My Phone", "Device unavailable or permission denied.", ToolTipIcon.Info);
        });

        private void WithPhoneTarget(Action<DeviceConnection> action)
        {
            var peers = _connectionManager.GetActiveConnections().Values.ToArray();
            if (peers.Length == 0)
            {
                _notifyIcon.ShowBalloonTip(2000, "LinkDeck", "Connect a phone first.", ToolTipIcon.Info);
                return;
            }
            if (peers.Length == 1) { action(peers[0]); return; }
            var picker = new ContextMenuStrip();
            foreach (var peer in peers)
                picker.Items.Add($"{peer.RemoteDeviceName} · {peer.RemoteDeviceId}", null, (_, _) => action(peer));
            picker.Closed += (_, _) => PostToUi(picker.Dispose);
            picker.Show(Cursor.Position);
        }

        private void SendClipboardToPhone() => WithPhoneTarget(async peer =>
        {
            bool queued = false;
            try { queued = await _clipboardPlugin.SendCurrentAsync(peer); }
            catch (Exception ex) { FileLogger.Warning("Clipboard", $"Send unavailable ({ex.GetType().Name})"); }
            if (!_notifyIcon.Visible) return;
            _notifyIcon.ShowBalloonTip(2000, "Clipboard", queued ? $"Clipboard queued for {peer.RemoteDeviceName}" :
                "No shareable text or image (PNG up to 1 MB), or phone unavailable.", ToolTipIcon.Info);
        });

        private void GetPhoneClipboard() => WithPhoneTarget(peer =>
        {
            if (!_clipboardPlugin.RequestRemoteClipboard(peer))
                _notifyIcon.ShowBalloonTip(2000, "Clipboard", "Clipboard request unavailable.", ToolTipIcon.Info);
        });

        private async void SendFileToPhone()
        {
            string? devId = _connectionManager.GetActiveConnections().Keys.FirstOrDefault();
            if (devId == null)
            {
                MessageBox.Show("No phone is currently connected.", "Send File", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var ofd = new OpenFileDialog
            {
                Title = "Select File to Send to Phone",
                Filter = "All Files (*.*)|*.*"
            };

            if (ofd.ShowDialog() == DialogResult.OK)
            {
                _notifyIcon.ShowBalloonTip(3000, "Sending File", $"Sending {Path.GetFileName(ofd.FileName)}...", ToolTipIcon.Info);
                try { await _filePlugin.SendFileToPhoneAsync(devId, ofd.FileName); }
                catch (UnauthorizedAccessException ex)
                {
                    _notifyIcon.ShowBalloonTip(3000, "File not sent", ex.Message, ToolTipIcon.Warning);
                }
            }
        }

        private void ExitApp()
        {
            FileLogger.Info("TrayApp", "Exiting LinkDeck Windows application");
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();

            _discoveryManager.Stop();
            _discoveryManager.Dispose();

            _connectionManager.Stop();
            _connectionManager.Dispose();

            _clipboardMonitor.Dispose();
            _hotkeyManager.Dispose();
            _mediaSessionManager.Dispose();
            _browserMediaBridge.Dispose();
            _audioManager.Dispose();

            _ = _pluginManager.ShutdownAllAsync();

            Application.Exit();
        }
    }
}
