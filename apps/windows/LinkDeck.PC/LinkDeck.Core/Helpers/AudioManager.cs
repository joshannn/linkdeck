using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using LinkDeck.Core.Logging;
using NAudio.CoreAudioApi;

namespace LinkDeck.Core.Helpers
{
    public record VolumeAppSession(string Name, int Pid, int Level, bool Muted);
    public record AudioOutputDevice(string Id, string Name, bool IsDefault);

    public record AudioStateSnapshot(
        int MasterLevel,
        bool MasterMuted,
        List<VolumeAppSession> AppSessions,
        List<AudioOutputDevice> OutputDevices,
        bool MicMuted
    );

    /// <summary>
    /// Wraps Windows Core Audio APIs via NAudio:
    /// - Master volume and mute
    /// - Per-process audio session mixer
    /// - Output device enumeration and selection
    /// - Microphone mute/unmute toggle
    /// </summary>
    public class AudioManager : IDisposable
    {
        private readonly MMDeviceEnumerator _deviceEnumerator = new();

        public event Action? VolumeChanged;

        public AudioStateSnapshot GetCurrentState()
        {
            int masterLevel = 0;
            bool masterMuted = false;
            var apps = new List<VolumeAppSession>();
            var outputs = new List<AudioOutputDevice>();
            bool micMuted = false;

            try
            {
                using var defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (defaultDevice != null)
                {
                    masterLevel = (int)Math.Round(defaultDevice.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                    masterMuted = defaultDevice.AudioEndpointVolume.Mute;

                    // Enumerate per-application sessions
                    var sessionManager = defaultDevice.AudioSessionManager;
                    var sessions = sessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        int pid = (int)session.GetProcessID;
                        if (pid == 0) continue; // System sounds

                        string name = "Unknown";
                        try
                        {
                            var proc = Process.GetProcessById(pid);
                            name = proc.ProcessName;
                        }
                        catch { }

                        int appLevel = (int)Math.Round(session.SimpleAudioVolume.Volume * 100);
                        bool appMuted = session.SimpleAudioVolume.Mute;

                        apps.Add(new VolumeAppSession(name, pid, appLevel, appMuted));
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Error querying render devices: {ex.Message}");
            }

            // Output devices
            try
            {
                string defaultId = "";
                try
                {
                    using var def = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defaultId = def.ID;
                }
                catch { }

                var devices = _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var d in devices)
                {
                    using (d)
                    {
                        outputs.Add(new AudioOutputDevice(d.ID, d.FriendlyName, d.ID == defaultId));
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Error querying output endpoints: {ex.Message}");
            }

            // Microphone
            try
            {
                using var micDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                if (micDevice != null)
                {
                    micMuted = micDevice.AudioEndpointVolume.Mute;
                }
            }
            catch (Exception ex)
            {
                FileLogger.Debug("AudioManager", $"Mic endpoint query error: {ex.Message}");
            }

            return new AudioStateSnapshot(masterLevel, masterMuted, apps, outputs, micMuted);
        }

        public void SetMasterVolume(int level, bool? muted = null)
        {
            try
            {
                using var defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (defaultDevice != null)
                {
                    float scalar = Math.Clamp(level / 100f, 0f, 1f);
                    defaultDevice.AudioEndpointVolume.MasterVolumeLevelScalar = scalar;
                    if (muted.HasValue)
                    {
                        defaultDevice.AudioEndpointVolume.Mute = muted.Value;
                    }
                    VolumeChanged?.Invoke();
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Failed to set master volume: {ex.Message}");
            }
        }

        public void SetAppVolume(int pid, int level, bool? muted = null)
        {
            try
            {
                using var defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (defaultDevice != null)
                {
                    var sessions = defaultDevice.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        if ((int)s.GetProcessID == pid)
                        {
                            s.SimpleAudioVolume.Volume = Math.Clamp(level / 100f, 0f, 1f);
                            if (muted.HasValue)
                            {
                                s.SimpleAudioVolume.Mute = muted.Value;
                            }
                            VolumeChanged?.Invoke();
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Failed to set app volume for PID {pid}: {ex.Message}");
            }
        }

        public bool ToggleMicMute()
        {
            try
            {
                using var micDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                if (micDevice != null)
                {
                    bool current = micDevice.AudioEndpointVolume.Mute;
                    micDevice.AudioEndpointVolume.Mute = !current;
                    VolumeChanged?.Invoke();
                    FileLogger.Info("AudioManager", $"Microphone mute toggled to: {!current}");
                    return !current;
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Failed to toggle mic mute: {ex.Message}");
            }
            return false;
        }

        public bool IsMicMuted()
        {
            try
            {
                using var micDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                return micDevice?.AudioEndpointVolume.Mute ?? false;
            }
            catch
            {
                return false;
            }
        }

        public bool SetDefaultOutputDevice(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;
            try
            {
                var devices = _deviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                bool isActiveOutput = false;
                foreach (var device in devices)
                {
                    using (device)
                    {
                        if (string.Equals(device.ID, deviceId, StringComparison.OrdinalIgnoreCase))
                        {
                            isActiveOutput = true;
                            break;
                        }
                    }
                }
                if (!isActiveOutput)
                {
                    FileLogger.Warning("AudioManager", "Refused to select an output endpoint that is not active.");
                    return false;
                }

                var policy = (IPolicyConfig)new PolicyConfigClient();
                int multimediaHr = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                if (multimediaHr < 0)
                {
                    Marshal.ThrowExceptionForHR(multimediaHr);
                }

                int consoleHr = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                if (consoleHr < 0)
                {
                    FileLogger.Warning("AudioManager", $"Output switched for multimedia role, but console role returned 0x{consoleHr:X8}.");
                }

                VolumeChanged?.Invoke();
                FileLogger.Info("AudioManager", $"Default output device switched to {deviceId}.");
                return true;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Failed to switch default output device: {ex.Message}");
                return false;
            }
        }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigClient { }

        private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

        [Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig]
            int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
            [PreserveSig]
            int GetDeviceFormat(string pszDeviceName, bool bDefault, IntPtr ppFormat);
            [PreserveSig]
            int ResetDeviceFormat(string pszDeviceName);
            [PreserveSig]
            int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
            [PreserveSig]
            int GetProcessingPeriod(string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            [PreserveSig]
            int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
            [PreserveSig]
            int GetShareMode(string pszDeviceName, IntPtr pMode);
            [PreserveSig]
            int SetShareMode(string pszDeviceName, IntPtr mode);
            [PreserveSig]
            int GetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
            [PreserveSig]
            int SetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
            [PreserveSig]
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ERole role);
            [PreserveSig]
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bVisible);
        }

        public void Dispose()
        {
            _deviceEnumerator.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
