using System;
using System.Diagnostics;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    /// <summary>
    /// Helper to inspect and configure Windows Defender Firewall rules for LinkDeck.
    /// Uses netsh advfirewall commands.
    /// </summary>
    public static class FirewallHelper
    {
        private const string RuleNamePrefix = "LinkDeck";

        public static string GetAddRulesScript()
        {
            return @"netsh advfirewall firewall add rule name=""LinkDeck TCP"" dir=in action=allow protocol=TCP localport=17160-17260" + Environment.NewLine +
                   @"netsh advfirewall firewall add rule name=""LinkDeck UDP"" dir=in action=allow protocol=UDP localport=17160";
        }

        public static bool IsRuleConfigured()
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "advfirewall firewall show rule name=\"LinkDeck TCP\"")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    var output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit();
                    return output.Contains("LinkDeck TCP", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Debug("FirewallHelper", $"Error checking firewall: {ex.Message}");
            }
            return false;
        }

        public static bool TryAddFirewallRules()
        {
            try
            {
                var psiTcp = new ProcessStartInfo("netsh", "advfirewall firewall add rule name=\"LinkDeck TCP\" dir=in action=allow protocol=TCP localport=17160-17260")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true
                };
                using var p1 = Process.Start(psiTcp);
                p1?.WaitForExit();

                var psiUdp = new ProcessStartInfo("netsh", "advfirewall firewall add rule name=\"LinkDeck UDP\" dir=in action=allow protocol=UDP localport=17160")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true
                };
                using var p2 = Process.Start(psiUdp);
                p2?.WaitForExit();

                FileLogger.Info("FirewallHelper", "Firewall rules added successfully");
                return true;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("FirewallHelper", $"Failed to add firewall rules with elevation: {ex.Message}");
                return false;
            }
        }
    }
}
