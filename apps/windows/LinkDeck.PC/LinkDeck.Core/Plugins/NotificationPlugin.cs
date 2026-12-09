using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;
using Microsoft.Toolkit.Uwp.Notifications;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace LinkDeck.Core.Plugins
{
    public record MirroredNotification(
        string Id,
        string AppName,
        string Title,
        string Text,
        bool IsRepliable,
        DateTime Timestamp
    );

    /// <summary>
    /// Handles mirroring of Android notifications to Windows desktop toast notifications,
    /// enabling inline replies and dismiss actions sent back to the phone.
    /// Supports Do Not Disturb mode and per-app blocking.
    /// </summary>
    public class NotificationPlugin : IPlugin
    {
        public string Name => "notification";
        public string PacketTypePrefix => "linkdeck.notification.";

        private readonly ConnectionManager _connectionManager;
        private readonly ConcurrentDictionary<string, MirroredNotification> _activeNotifications = new();
        private readonly ConcurrentDictionary<string, bool> _blockedApps = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _notificationDeviceMap = new(); // notifId -> deviceId
        private UserNotificationListener? _windowsListener;
        private bool _windowsListenerSubscribed;

        public bool IsDoNotDisturb { get; set; } = false;

        public event Action<MirroredNotification>? NotificationPosted;
        public event Action<string>? NotificationDismissed;

        public NotificationPlugin(ConnectionManager connectionManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync()
        {
            try
            {
                ToastNotificationManagerCompat.OnActivated += OnToastActivated;
                _windowsListener = UserNotificationListener.Current;
                if (_windowsListener.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed)
                    StartWindowsNotificationListener();
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Windows notification mirroring is unavailable until LinkDeck has package identity and listener access: {ex.Message}");
            }
            return Task.CompletedTask;
        }

        /// <summary>Must be invoked by an explicit user action on the WinForms UI thread.</summary>
        public async Task<string> RequestWindowsNotificationAccessAsync()
        {
            try
            {
                _windowsListener ??= UserNotificationListener.Current;
                var access = await _windowsListener.RequestAccessAsync();
                if (access != UserNotificationListenerAccessStatus.Allowed)
                    return access == UserNotificationListenerAccessStatus.Denied
                        ? "Windows notification access was denied. Change it in Windows Settings to enable mirroring."
                        : "Windows notification access was not granted.";

                StartWindowsNotificationListener();
                await SyncCurrentWindowsNotificationsAsync();
                return "Windows notification access is enabled. New Windows alerts will appear on Android.";
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Could not request Windows notification access: {ex.Message}");
                return "Windows notification access requires the signed LinkDeck identity package and user permission. Install the identity-enabled Windows release, then try again.";
            }
        }

        private void StartWindowsNotificationListener()
        {
            if (_windowsListener == null || _windowsListenerSubscribed) return;
            _windowsListener.NotificationChanged += OnWindowsNotificationChanged;
            _windowsListenerSubscribed = true;
            FileLogger.Info("NotificationPlugin", "Windows notification listener is active");
        }

        private void OnWindowsNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
        {
            if (args.ChangeKind == UserNotificationChangedKind.Added)
                _ = ForwardWindowsNotificationAsync(args.UserNotificationId);
            else if (args.ChangeKind == UserNotificationChangedKind.Removed)
                _connectionManager.Broadcast(new Packet
                {
                    Type = PacketTypes.NotificationDismiss,
                    Body = JsonSerializer.SerializeToElement(new { id = args.UserNotificationId.ToString(System.Globalization.CultureInfo.InvariantCulture) })
                });
        }

        private async Task SyncCurrentWindowsNotificationsAsync()
        {
            if (_windowsListener == null || _windowsListener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return;
            try
            {
                var notifications = await _windowsListener.GetNotificationsAsync(NotificationKinds.Toast);
                foreach (var notification in notifications)
                    await ForwardWindowsNotificationAsync(notification.Id);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Could not sync current Windows notifications: {ex.Message}");
            }
        }

        private Task ForwardWindowsNotificationAsync(uint notificationId)
        {
            try
            {
                if (_windowsListener == null || _windowsListener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return Task.CompletedTask;
                var notification = _windowsListener.GetNotification(notificationId);
                if (notification == null) return Task.CompletedTask;

                var appName = notification.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";
                if (string.Equals(appName, "LinkDeck", StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;

                var binding = notification.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                if (binding == null) return Task.CompletedTask;
                var texts = binding.GetTextElements().Select(element => element.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
                if (texts.Length == 0) return Task.CompletedTask;

                var body = new
                {
                    id = notificationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    source = "windows",
                    app = appName,
                    title = texts[0],
                    text = string.Join(Environment.NewLine, texts.Skip(1))
                };
                _connectionManager.Broadcast(new Packet
                {
                    Type = PacketTypes.NotificationPost,
                    Body = JsonSerializer.SerializeToElement(body)
                });
                FileLogger.Debug("NotificationPlugin", $"Forwarded a Windows notification from {appName}");
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                FileLogger.Debug("NotificationPlugin", $"Could not forward Windows notification {notificationId}: {ex.Message}");
                return Task.CompletedTask;
            }
        }

        public IReadOnlyCollection<string> GetBlockedApps() => _blockedApps.Keys.ToList();

        public void SetAppBlocked(string appName, bool blocked)
        {
            if (blocked) _blockedApps[appName] = true;
            else _blockedApps.TryRemove(appName, out _);
        }

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.NotificationPost:
                    HandleIncomingNotification(connection, packet);
                    break;

                case PacketTypes.NotificationDismiss:
                    HandleRemoteDismiss(packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void HandleIncomingNotification(DeviceConnection connection, Packet packet)
        {
            if (IsDoNotDisturb)
            {
                FileLogger.Debug("NotificationPlugin", "Notification dropped: DND is enabled");
                return;
            }

            var body = packet.Body;
            string id = body.TryGetProperty("id", out var idP) ? idP.GetString() ?? Guid.NewGuid().ToString() : Guid.NewGuid().ToString();
            string app = body.TryGetProperty("app", out var aP) ? aP.GetString() ?? "Phone" : "Phone";
            string title = body.TryGetProperty("title", out var tP) ? tP.GetString() ?? "" : "";
            string text = body.TryGetProperty("text", out var txP) ? txP.GetString() ?? "" : "";
            bool repliable = body.TryGetProperty("repliable", out var rP) && rP.GetBoolean();

            if (_blockedApps.ContainsKey(app))
            {
                FileLogger.Debug("NotificationPlugin", $"Notification dropped: app {app} is in blocklist");
                return;
            }

            var notif = new MirroredNotification(id, app, title, text, repliable, DateTime.Now);
            _activeNotifications[id] = notif;
            if (connection.RemoteDeviceId != null)
            {
                _notificationDeviceMap[id] = connection.RemoteDeviceId;
            }

            NotificationPosted?.Invoke(notif);
            FileLogger.Info("NotificationPlugin", "Received notification from a paired phone");
            ShowWindowsToast(notif);
        }

        private void ShowWindowsToast(MirroredNotification notif)
        {
            try
            {
                var builder = new ToastContentBuilder()
                    .AddText($"{notif.AppName}: {notif.Title}")
                    .AddText(notif.Text)
                    .AddArgument("notifId", notif.Id);

                if (notif.IsRepliable)
                {
                    builder.AddInputTextBox("replyText", "Type a reply...")
                           .AddButton(new ToastButton()
                               .SetContent("Reply")
                               .SetTextBoxId("replyText")
                               .AddArgument("action", "reply")
                               .AddArgument("notifId", notif.Id))
                           .AddButton(new ToastButton()
                               .SetContent("Dismiss")
                               .AddArgument("action", "dismiss")
                               .AddArgument("notifId", notif.Id));
                }
                else
                {
                    builder.AddButton(new ToastButton()
                               .SetContent("Dismiss")
                               .AddArgument("action", "dismiss")
                               .AddArgument("notifId", notif.Id));
                }

                builder.Show();
                FileLogger.Info("NotificationPlugin", "Displayed mirrored phone notification on Windows");
            }
            catch (Exception ex)
            {
                FileLogger.Debug("NotificationPlugin", $"Failed to display Windows toast: {ex.Message}");
            }
        }

        private void OnToastActivated(ToastNotificationActivatedEventArgsCompat e)
        {
            try
            {
                var args = ToastArguments.Parse(e.Argument);
                if (!args.TryGetValue("notifId", out var notifId)) return;

                if (!_notificationDeviceMap.TryGetValue(notifId, out var deviceId)) return;

                if (args.TryGetValue("action", out var action))
                {
                    if (action == "reply")
                    {
                        var userInput = e.UserInput;
                        if (userInput.TryGetValue("replyText", out var replyObj) && replyObj is string replyText && !string.IsNullOrWhiteSpace(replyText))
                        {
                            SendReplyToPhone(deviceId, notifId, replyText);
                        }
                    }
                    else if (action == "dismiss")
                    {
                        SendDismissToPhone(deviceId, notifId);
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Error handling toast activation: {ex.Message}");
            }
        }

        public void SendReplyToPhone(string deviceId, string notifId, string text)
        {
            var body = JsonSerializer.SerializeToElement(new { id = notifId, text });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.NotificationReply, Body = body });
            FileLogger.Info("NotificationPlugin", $"Sent reply to notification {notifId}");
        }

        public void SendDismissToPhone(string deviceId, string notifId)
        {
            var body = JsonSerializer.SerializeToElement(new { id = notifId });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.NotificationDismiss, Body = body });
            _activeNotifications.TryRemove(notifId, out _);
            _notificationDeviceMap.TryRemove(notifId, out _);
            NotificationDismissed?.Invoke(notifId);
        }

        private void HandleRemoteDismiss(Packet packet)
        {
            if (packet.Body.TryGetProperty("id", out var idP))
            {
                var id = idP.GetString();
                if (!string.IsNullOrEmpty(id))
                {
                    _activeNotifications.TryRemove(id, out _);
                    _notificationDeviceMap.TryRemove(id, out _);
                    NotificationDismissed?.Invoke(id);
                }
            }
        }

        public Task ShutdownAsync()
        {
            try
            {
                ToastNotificationManagerCompat.OnActivated -= OnToastActivated;
            }
            catch { }
            if (_windowsListener != null && _windowsListenerSubscribed)
            {
                _windowsListener.NotificationChanged -= OnWindowsNotificationChanged;
                _windowsListenerSubscribed = false;
            }
            return Task.CompletedTask;
        }
    }
}
