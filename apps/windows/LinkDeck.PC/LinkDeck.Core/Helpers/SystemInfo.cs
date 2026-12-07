using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    public record BatteryStatus(int Level, bool IsCharging, bool HasBattery);
    public record RamStatus(long TotalMb, long UsedMb, int PercentUsed);

    public record PcStatusSnapshot(
        string PcName,
        string LocalIp,
        string LoggedInUser,
        long UptimeSeconds,
        int CpuUsagePercent,
        RamStatus Ram,
        BatteryStatus Battery,
        string OsVersion
    );

    /// <summary>
    /// Queries local Windows system diagnostic info: CPU load, RAM usage, battery, uptime, and user.
    /// </summary>
    public static class SystemInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private static PerformanceCounter? _cpuCounter;
        private static DateTime _startTime = DateTime.UtcNow;

        static SystemInfo()
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue(); // First call returns 0
            }
            catch (Exception ex)
            {
                FileLogger.Debug("SystemInfo", $"CPU PerformanceCounter unavailable: {ex.Message}");
            }
        }

        public static PcStatusSnapshot GetSnapshot()
        {
            string pcName = Environment.MachineName;
            string user = Environment.UserName;
            string localIp = GetPrimaryLocalIp();
            long uptimeSeconds = (long)(DateTime.UtcNow - Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalSeconds;
            try
            {
                uptimeSeconds = (long)(TimeSpan.FromMilliseconds(Environment.TickCount64).TotalSeconds);
            }
            catch { }

            int cpu = GetCpuUsage();
            var ram = GetRamStatus();
            var battery = GetBatteryStatus();
            string os = RuntimeInformation.OSDescription;

            return new PcStatusSnapshot(
                PcName: pcName,
                LocalIp: localIp,
                LoggedInUser: user,
                UptimeSeconds: uptimeSeconds,
                CpuUsagePercent: cpu,
                Ram: ram,
                Battery: battery,
                OsVersion: os
            );
        }

        public static int GetCpuUsage()
        {
            try
            {
                if (_cpuCounter != null)
                {
                    float val = _cpuCounter.NextValue();
                    return (int)Math.Clamp(Math.Round(val), 0, 100);
                }
            }
            catch { }
            return 0;
        }

        public static RamStatus GetRamStatus()
        {
            try
            {
                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref mem))
                {
                    long totalMb = (long)(mem.ullTotalPhys / (1024 * 1024));
                    long availMb = (long)(mem.ullAvailPhys / (1024 * 1024));
                    long usedMb = totalMb - availMb;
                    int percent = (int)mem.dwMemoryLoad;
                    return new RamStatus(totalMb, usedMb, percent);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Debug("SystemInfo", $"RAM status error: {ex.Message}");
            }
            return new RamStatus(0, 0, 0);
        }

        public static BatteryStatus GetBatteryStatus()
        {
            try
            {
                if (GetSystemPowerStatus(out var status))
                {
                    bool hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryFlag != 255;
                    bool isCharging = (status.ACLineStatus == 1);
                    int level = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 100;
                    return new BatteryStatus(level, isCharging, hasBattery);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Debug("SystemInfo", $"Battery status error: {ex.Message}");
            }
            return new BatteryStatus(100, true, false);
        }

        public static string GetPrimaryLocalIp()
        {
            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var iface in interfaces)
                {
                    if (iface.OperationalStatus != OperationalStatus.Up ||
                        iface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    var ipProps = iface.GetIPProperties();
                    foreach (var addr in ipProps.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addr.Address))
                        {
                            return addr.Address.ToString();
                        }
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }
    }
}
