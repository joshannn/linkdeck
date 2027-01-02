using System;
using System.Drawing;
using System.IO;
using System.Linq;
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

            // 8. Build context menu and NotifyIcon
            _contextMenu = BuildContextMenu();
            _notifyIcon = new NotifyIcon
            {
                Icon = LinkDeckIcons.Disconnected,
                ContextMenuStrip = _contextMenu,
                Text = "LinkDeck - Disconnected",
                Visible = true
            };
            _notifyIcon.DoubleClick += (s, e) => ShowSettings();

            // 9. Wire events
            WireEvents();

            // 10. Start services asynchronously
            StartServicesAsync();
        }

        private ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip();

            var statusItem = new ToolStripMenuItem("Devices && privacy...", null, (_, _) =>
            {
                ShowSettings();
                _settingsForm?.ShowDevices();
            });
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());

            var mediaItem = new ToolStripMenuItem("Phone Media Controller...", null, (s, e) => ShowMediaFlyout());
            menu.Items.Add(mediaItem);

            var phoneDataItem = new ToolStripMenuItem("Phone Call History && Messages...", null, (s, e) => ShowPhoneData());
            menu.Items.Add(phoneDataItem);

            var windowsNotificationsItem = new ToolStripMenuItem("Enable Windows notifications on Android...", null, async (s, e) =>
            {
                var result = await _notificationPlugin.RequestWindowsNotificationAccessAsync();
                MessageBox.Show(result, "LinkDeck Windows notifications", MessageBoxButtons.OK,
                    result.StartsWith("Windows notification access is enabled", StringComparison.Ordinal)
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning);
            });


            menu.Items.Add(new ToolStripSeparator());
            var findItem = menu.Items.Add("Find My Phone", null, (_, _) => FindMyPhone(true));
            var stopItem = menu.Items.Add("Stop Phone Ring", null, (_, _) => FindMyPhone(false));
            menu.Items.Add("Stop PC Ring", null, (_, _) => _findPhonePlugin.StopLocal());

            menu.Items.Add(new ToolStripSeparator());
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

            menu.Items.Add(new ToolStripSeparator());
            var muteMicItem = new ToolStripMenuItem("Toggle Microphone Mute", null, (s, e) => _micPlugin.ToggleMic());
            menu.Items.Add(muteMicItem);

            var browserMediaItem = new ToolStripMenuItem("Browser Media Extension Setup...", null, (s, e) => ShowBrowserMediaSetup());
            var setup = new ToolStripMenuItem("Setup");
            setup.DropDownItems.Add(windowsNotificationsItem);
            setup.DropDownItems.Add(browserMediaItem);
            menu.Items.Add(setup);
            menu.Opening += (_, _) =>
            {
                UpdateTrayStatus();
                bool online = _connectionManager.GetActiveConnections().Count > 0;
                foreach (var item in new[] { mediaItem, phoneDataItem, findItem, stopItem, sendClipItem, getClipItem, sendFileItem })
                    item.Enabled = online;
                muteMicItem.Text = _audioManager.IsMicMuted() ? "Unmute PC microphone" : "Mute PC microphone";
            };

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
            _screenSharePlugin.IncomingShareRequested += (connection, direction, port, sourceWidth, sourceHeight, audio) =>
            {
                PostToUi(() => HandleScreenShareRequest(connection, direction, port, sourceWidth, sourceHeight, audio));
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

        private void ShowSharingBar(DeviceConnection peer, string name, bool audio)
        {
            var bar = new LinkDeckForm
            {
                Text = $"Sharing {(audio ? "screen and sound" : "screen")} with {name}",
                FormBorderStyle = FormBorderStyle.FixedToolWindow, TopMost = true,
                ClientSize = new Size(395, 46), StartPosition = FormStartPosition.Manual,
                Location = new Point(24, 24)
            };
            var touch = new CheckBox { Text = "Allow phone touch and keyboard", AutoSize = true, Left = 10, Top = 13 };
            var stop = new Button { Text = "Stop sharing", Left = 265, Top = 7, Width = 120, Height = 32 };
            bar.Controls.AddRange([touch, stop]);
            touch.CheckedChanged += (_, _) => _screenSharePlugin.SetLocalInputPermission(peer, touch.Checked);
            stop.Click += (_, _) => bar.Close();
            bool ended = false;
            void Stopped(DeviceConnection connection)
            {
                if (connection != peer) return;
                ended = true;
                PostToUi(() => { if (!bar.IsDisposed) bar.Close(); });
            }
            _screenSharePlugin.ShareStopped += Stopped;
            bar.FormClosed += (_, _) =>
            {
                _screenSharePlugin.ShareStopped -= Stopped;
                if (!ended) _screenSharePlugin.StopShare(peer);
            };
            bar.Show();
        }

        private void HandleScreenShareRequest(DeviceConnection connection, string direction, int port, int sourceWidth, int sourceHeight, ScreenAudioOffer? audio)
        {
            if (!ScreenSharePlugin.CanShare(connection) || connection.RemoteDeviceId is not string id) return;
            var device = _deviceStore.Get(id);
            if (device == null || !string.Equals(device.CertFingerprint, connection.RemoteFingerprint, StringComparison.OrdinalIgnoreCase)) return;
            if (direction is not ("pc_to_phone" or "phone_to_pc")) { _screenSharePlugin.RejectShare(connection); return; }
            bool desktop = direction == "pc_to_phone";
            bool shareAudio = desktop && audio != null && device.TrustedAudio;
            bool remembered = device.TrustedScreen;
            if (!remembered)
            {
                using var dialog = new ShareApprovalForm(device.DeviceName, desktop, audio != null);
                if (dialog.ShowDialog() != DialogResult.OK || !ScreenSharePlugin.CanShare(connection))
                {
                    _screenSharePlugin.RejectShare(connection);
                    return;
                }
                shareAudio = desktop && audio != null && dialog.Audio;
                if (dialog.Remember)
                {
                    try
                    {
                        remembered = _deviceStore.UpdatePermissions(device, device.DeviceName, device.EnabledPlugins, device.SendPlugins, true, shareAudio);
                    }
                    catch (Exception) { remembered = false; }
                    if (!remembered) { _screenSharePlugin.RejectShare(connection, "Could not save screen access"); return; }
                }
            }
            bool StillAllowed()
            {
                var saved = _deviceStore.Get(id);
                return !remembered || (saved?.TrustedScreen == true && (!shareAudio || saved.TrustedAudio));
            }
            if (desktop)
            {
                try
                {
                    _screenSharePlugin.AcceptPcShare(connection, port, false, shareAudio ? audio : null, StillAllowed);
                    ShowSharingBar(connection, device.DeviceName, shareAudio);
                }
                catch (Exception ex)
                {
                    FileLogger.Warning("ScreenShare", $"Screen request ended: {ex.Message}");
                    _screenSharePlugin.StopShare(connection);
                    _screenSharePlugin.RejectShare(connection);
                }
                return;
            }

            if (direction == "phone_to_pc")
            {
                try
                {
                    _screenSharePlugin.AcceptPhoneShare(connection, sourceWidth, sourceHeight, StillAllowed, audio);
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
                    () => WithPhoneTarget(peer =>
                    {
                        if (peer.RemoteDeviceId is not string id) return;
                        bool playing = _mediaPlugin.GetPhoneMediaState(peer)?.IsPlaying ?? false;
                        _mediaPlugin.SendCommandToPhone(id, playing ? "pause" : "play");
                    }),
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
            var active = _connectionManager.GetActiveConnections().Values.ToArray();
            if (_mediaFlyout is { IsDisposed: false } flyout && !active.Contains(flyout.Peer))
                flyout.Close();
            string status = active.Length switch
            {
                0 => "Disconnected",
                1 => active[0].RemoteDeviceName ?? "Phone connected",
                _ => $"{active.Length} devices connected"
            };
            if (status.Length > 48) status = status[..47] + "…";
            if (_activePairingForm == null) _notifyIcon.Icon = active.Length > 0 ? LinkDeckIcons.Connected : LinkDeckIcons.Disconnected;
            _notifyIcon.Text = $"LinkDeck - {status}";
            _contextMenu.Items[0].Text = $"{status.Replace("&", "&&")} · Devices && privacy...";
        }

        private void ShowPairingDialog(PairingRequest request)
        {
            if (!_connectionManager.IsCurrentRequest(request)) return;
            _notifyIcon.Icon = LinkDeckIcons.Pairing;
            _activePairingForm?.Close();
            using var dialog = new PairingForm(request, () => _connectionManager.IsCurrentRequest(request));
            _activePairingForm = dialog;

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                if (!_connectionManager.AcceptPairing(request, dialog.TrustedScreen))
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
            if (_settingsForm.WindowState == FormWindowState.Minimized)
                _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.Show();
            _settingsForm.BringToFront();
        }

        private void ShowMediaFlyout() => WithPhoneTarget(peer =>
        {
            if (_mediaFlyout is { IsDisposed: false } current && !ReferenceEquals(current.Peer, peer))
                current.Close();
            if (_mediaFlyout == null || _mediaFlyout.IsDisposed)
                _mediaFlyout = new MediaFlyout(_mediaPlugin, _volumePlugin, peer);
            _mediaFlyout.Show();
            _mediaFlyout.BringToFront();
        });

        private void ShowPhoneData() => WithPhoneTarget(peer =>
        {
            using var form = new PhoneDataForm(_phonePlugin, peer, peer.RemoteDeviceName ?? "Phone");
            form.ShowDialog();
        });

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
            {
                string id = peer.RemoteDeviceId ?? "";
                string name = (peer.RemoteDeviceName ?? "Phone").Replace("&", "&&");
                picker.Items.Add($"{name} · {id[Math.Max(0, id.Length - 6)..]}", null, (_, _) =>
                {
                    if (_connectionManager.GetActiveConnections().Values.Contains(peer)) action(peer);
                    else _notifyIcon.ShowBalloonTip(2000, "LinkDeck", "Phone disconnected. Choose again.", ToolTipIcon.Info);
                });
            }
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

        private void SendFileToPhone() => WithPhoneTarget(async peer =>
        {
            if (peer.RemoteDeviceId is not string devId) return;
            using var ofd = new OpenFileDialog
            {
                Title = $"Send file to {peer.RemoteDeviceName ?? "Phone"}",
                Filter = "All Files (*.*)|*.*"
            };

            if (ofd.ShowDialog() == DialogResult.OK)
            {
                if (!_connectionManager.GetActiveConnections().Values.Contains(peer))
                {
                    _notifyIcon.ShowBalloonTip(3000, "File not sent", "Phone disconnected. Choose again.", ToolTipIcon.Warning);
                    return;
                }
                _notifyIcon.ShowBalloonTip(3000, "Sending File", $"Sending {Path.GetFileName(ofd.FileName)}...", ToolTipIcon.Info);
                try { await _filePlugin.SendFileToPhoneAsync(devId, ofd.FileName); }
                catch (UnauthorizedAccessException ex)
                {
                    _notifyIcon.ShowBalloonTip(3000, "File not sent", ex.Message, ToolTipIcon.Warning);
                }
            }
        });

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
