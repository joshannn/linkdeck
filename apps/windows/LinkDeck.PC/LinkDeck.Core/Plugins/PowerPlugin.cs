using System;
using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles PC power commands: Shutdown, Restart, Sleep, Hibernate, Lock, Sign out,
    /// with optional delay timers, cancel capability, and Windows notification warnings.
    /// </summary>
    public class PowerPlugin : IPlugin
    {
        public string Name => "power";
        public string PacketTypePrefix => "linkdeck.power.";

        private readonly AppSettings _appSettings;
        private CancellationTokenSource? _pendingPowerCts;
        private readonly object _lock = new();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool LockWorkStation();

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
            ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint TokenQuery = 0x0008;
        private const uint SePrivilegeEnabled = 0x00000002;
        private const int ErrorNotAllAssigned = 1300;

        public event Action<string, int>? PowerCommandReceived; // action, delaySeconds
        public event Action? ScheduledPowerCancelled;

        public PowerPlugin(AppSettings appSettings)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type != PacketTypes.PowerCommand) return Task.CompletedTask;

            var body = packet.Body;
            bool cancel = body.TryGetProperty("cancel", out var cProp) && cProp.GetBoolean();
            if (cancel)
            {
                CancelScheduledPower();
                SendAck(connection, "cancel", "cancelled", "Scheduled power command cancelled");
                return Task.CompletedTask;
            }

            string action = body.TryGetProperty("action", out var aProp) ? aProp.GetString()?.ToLowerInvariant() ?? "" : "";
            int delaySeconds = body.TryGetProperty("delay", out var dProp) && dProp.TryGetInt32(out var dv) ? dv : 0;

            FileLogger.Info("PowerPlugin", $"Received power command: {action} (delay: {delaySeconds}s) from {connection.RemoteDeviceId}");
            PowerCommandReceived?.Invoke(action, delaySeconds);

            ExecutePowerAction(connection, action, delaySeconds);
            return Task.CompletedTask;
        }

        private void ExecutePowerAction(DeviceConnection connection, string action, int delaySeconds)
        {
            lock (_lock)
            {
                _pendingPowerCts?.Cancel();
                _pendingPowerCts?.Dispose();
                _pendingPowerCts = new CancellationTokenSource();
            }

            var token = _pendingPowerCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    if (delaySeconds > 0)
                    {
                        SendAck(connection, action, "scheduled", $"Action scheduled in {delaySeconds} seconds");
                        await Task.Delay(delaySeconds * 1000, token).ConfigureAwait(false);
                    }

                    if (token.IsCancellationRequested) return;

                    bool success = false;
                    string message = "";

                    switch (action)
                    {
                        case "shutdown":
                            (success, message) = RunShutdown("/s /t 0");
                            break;

                        case "restart":
                            (success, message) = RunShutdown("/r /t 0");
                            break;

                        case "sleep":
                            if (!EnableShutdownPrivilege())
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows did not grant the shutdown privilege required for Sleep.");
                            success = SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                            if (!success) message = new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not put the PC to sleep.").Message;
                            break;

                        case "hibernate":
                            if (!EnableShutdownPrivilege())
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows did not grant the shutdown privilege required for Hibernate.");
                            success = SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false);
                            if (!success) message = new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not hibernate the PC. Hibernation may be disabled.").Message;
                            break;

                        case "lock":
                            success = LockWorkStation();
                            if (!success) message = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                            break;

                        case "signout":
                            (success, message) = RunShutdown("/l");
                            break;

                        default:
                            message = $"Unknown action: {action}";
                            break;
                    }

                    SendAck(connection, action, success ? "executing" : "failed",
                        string.IsNullOrEmpty(message) && success ? "Windows accepted the power command" : message);
                }
                catch (OperationCanceledException)
                {
                    SendAck(connection, action, "cancelled", "Action was cancelled by user");
                }
                catch (Exception ex)
                {
                    FileLogger.Error("PowerPlugin", $"Error executing power command {action}", ex);
                    SendAck(connection, action, "failed", ex.Message);
                }
            }, token);
        }

        private static (bool Success, string Message) RunShutdown(string arguments)
        {
            string shutdownPath = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using var process = Process.Start(new ProcessStartInfo(shutdownPath, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process == null) return (false, "Windows could not start shutdown.exe");

            if (!process.WaitForExit(5000))
                return (true, "Windows accepted the power command");

            string output = process.StandardError.ReadToEnd().Trim();
            if (process.ExitCode == 0)
                return (true, "Windows accepted the power command");

            return (false, string.IsNullOrEmpty(output)
                ? $"shutdown.exe exited with code {process.ExitCode}"
                : output);
        }

        private static bool EnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
                return false;

            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid))
                    return false;

                var privileges = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SePrivilegeEnabled
                };
                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
                    return false;

                return Marshal.GetLastWin32Error() != ErrorNotAllAssigned;
            }
            finally
            {
                CloseHandle(token);
            }
        }

        public void CancelScheduledPower()
        {
            lock (_lock)
            {
                if (_pendingPowerCts != null)
                {
                    _pendingPowerCts.Cancel();
                    _pendingPowerCts.Dispose();
                    _pendingPowerCts = null;
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false });
            }
            catch { }

            ScheduledPowerCancelled?.Invoke();
            FileLogger.Info("PowerPlugin", "Scheduled power actions cancelled");
        }

        private static void SendAck(DeviceConnection connection, string action, string status, string message)
        {
            var body = JsonSerializer.SerializeToElement(new { action, status, message });
            connection.Send(new Packet { Type = PacketTypes.PowerAck, Body = body });
        }

        public Task ShutdownAsync()
        {
            CancelScheduledPower();
            return Task.CompletedTask;
        }
    }
}
