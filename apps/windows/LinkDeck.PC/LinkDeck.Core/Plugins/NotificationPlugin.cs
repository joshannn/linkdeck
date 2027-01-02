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
        private readonly NotificationRoutes<DeviceConnection> _routes = new();
        private readonly ConcurrentDictionary<string, bool> _blockedApps = new(StringComparer.OrdinalIgnoreCase);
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
                _connectionManager.DeviceConnected += PruneDisconnected;
                _connectionManager.DeviceDisconnected += RemoveDisconnected;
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
                    if (packet.Body.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        lock (_routes) _routes.Dismiss(connection, id.GetString()!, RemoveToast);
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
            if (!body.TryGetProperty("id", out var idP) || idP.ValueKind != JsonValueKind.String ||
                idP.GetString() is not { Length: > 0 and <= 1024 } id) return;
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
            lock (_routes)
            {
                if (!connection.Allows(PacketTypes.NotificationPost, false)) return;
                var route = _routes.Post(connection, notif, RemoveToast);
                if (route == null) return;
                ShowWindowsToast(route);
            }
            NotificationPosted?.Invoke(notif);
        }

        private void PruneDisconnected(DeviceConnection _)
        {
            lock (_routes) _routes.Prune(peer => peer.Allows(PacketTypes.NotificationPost, false), RemoveToast);
        }

        private void RemoveDisconnected(DeviceConnection peer, string reason)
        {
            lock (_routes) _routes.Prune(owner => owner != peer, RemoveToast);
        }

        private void RemoveToast(string tag)
        {
            try { ToastNotificationManagerCompat.History.Remove(tag, "LinkDeckPhone"); }
            catch (Exception) { FileLogger.Debug("NotificationPlugin", "Could not remove mirrored toast"); }
            NotificationDismissed?.Invoke(tag);
        }

        private void ShowWindowsToast(NotificationRoutes<DeviceConnection>.Entry route)
        {
            var notif = route.Notification;
            try
            {
                var builder = new ToastContentBuilder()
                    .AddText($"{notif.AppName}: {notif.Title}")
                    .AddText(notif.Text);

                if (notif.IsRepliable)
                {
                    builder.AddInputTextBox("replyText", "Type a reply...")
                           .AddButton(new ToastButton()
                               .SetContent("Reply")
                               .SetTextBoxId("replyText")
                               .AddArgument("action", "reply")
                               .AddArgument("route", route.ActionId))
                           .AddButton(new ToastButton()
                               .SetContent("Dismiss")
                               .AddArgument("action", "dismiss")
                               .AddArgument("route", route.ActionId));
                }
                else
                {
                    builder.AddButton(new ToastButton()
                               .SetContent("Dismiss")
                               .AddArgument("action", "dismiss")
                               .AddArgument("route", route.ActionId));
                }

                builder.Show(toast =>
                {
                    toast.Tag = route.Tag;
                    toast.Group = "LinkDeckPhone";
                });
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
                if (!args.TryGetValue("route", out var routeId) || !args.TryGetValue("action", out var action) ||
                    action is not ("reply" or "dismiss")) return;
                bool reply = action == "reply";
                var type = reply ? PacketTypes.NotificationReply : PacketTypes.NotificationDismiss;
                lock (_routes)
                {
                    var route = _routes.Resolve(routeId, reply, peer =>
                        peer.Allows(PacketTypes.NotificationPost, false) && peer.Allows(type, true));
                    if (route == null) return;
                    var id = route.Notification.Id;
                    var body = JsonSerializer.SerializeToElement(new { id });
                    if (reply)
                    {
                        if (!e.UserInput.TryGetValue("replyText", out var input) ||
                            input is not string text || string.IsNullOrWhiteSpace(text)) return;
                        body = JsonSerializer.SerializeToElement(new { id, text });
                    }
                    if (route.Owner.Send(new Packet { Type = type, Body = body }))
                        _routes.Dismiss(route.Owner, id, RemoveToast);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("NotificationPlugin", $"Toast action unavailable ({ex.GetType().Name})");
            }
        }

        public Task ShutdownAsync()
        {
            _connectionManager.DeviceConnected -= PruneDisconnected;
            _connectionManager.DeviceDisconnected -= RemoveDisconnected;
            lock (_routes) _routes.Prune(_ => false, RemoveToast);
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
