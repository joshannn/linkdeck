using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;
using Microsoft.Toolkit.Uwp.Notifications;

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
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Toast manager init warning: {ex.Message}");
            }
            return Task.CompletedTask;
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
            return Task.CompletedTask;
        }
    }
}
