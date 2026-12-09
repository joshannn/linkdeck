using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using LinkDeck.Core.Logging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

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
        private const uint CoInitMultithreaded = 0x0;
        private const int RpcEChangedMode = unchecked((int)0x80010106);

        private readonly MMDeviceEnumerator _deviceEnumerator;
        private readonly IMMNotificationClient _endpointNotificationClient;

        public event Action? VolumeChanged;

        public AudioManager()
        {
            _deviceEnumerator = new MMDeviceEnumerator();
            _endpointNotificationClient = new AudioEndpointNotificationClient(this);
            try
            {
                _deviceEnumerator.RegisterEndpointNotificationCallback(_endpointNotificationClient);
                FileLogger.Info("AudioManager", "Registered Windows audio endpoint notifications.");
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", "Could not register Windows audio endpoint notifications.", ex);
            }
        }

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
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                FileLogger.Warning("AudioManager", "Rejected an output switch request with an empty endpoint ID.");
                return false;
            }

            int coInitializeHr = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
            bool uninitializeCom = coInitializeHr >= 0;
            FileLogger.Info("AudioManager", $"Output switch COM initialization HRESULT=0x{coInitializeHr:X8}.");
            try
            {
                if (coInitializeHr < 0 && coInitializeHr != RpcEChangedMode)
                {
                    Marshal.ThrowExceptionForHR(coInitializeHr);
                }

                using var enumerator = new MMDeviceEnumerator();
                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                string? matchingName = null;
                foreach (var endpoint in devices)
                {
                    using (endpoint)
                    {
                        if (string.Equals(endpoint.ID, deviceId, StringComparison.Ordinal))
                        {
                            matchingName = endpoint.FriendlyName;
                        }
                    }
                }
                if (matchingName == null)
                {
                    FileLogger.Warning("AudioManager", $"Endpoint ID '{deviceId}' is not an active render endpoint; no switch was attempted.");
                    return false;
                }

                string beforeId = GetDefaultRenderEndpointId(enumerator);
                FileLogger.Info("AudioManager", $"Switching exact endpoint ID='{deviceId}', name='{matchingName}'. Default multimedia ID before='{beforeId}'.");

                var results = new Dictionary<ERole, int>();
                foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                {
                    results[role] = SetDefaultEndpointWithFallback(deviceId, role);
                }

                string afterId = GetDefaultRenderEndpointId(enumerator);
                VolumeChanged?.Invoke();
                bool multimediaSucceeded = results[ERole.eMultimedia] >= 0;
                bool defaultChanged = string.Equals(afterId, deviceId, StringComparison.Ordinal);
                FileLogger.Info("AudioManager", $"Output switch results: eConsole=0x{results[ERole.eConsole]:X8}, eMultimedia=0x{results[ERole.eMultimedia]:X8}, eCommunications=0x{results[ERole.eCommunications]:X8}; default multimedia ID after='{afterId}'.");

                if (!multimediaSucceeded || !defaultChanged)
                {
                    FileLogger.Warning("AudioManager", $"Output switch verification failed: requested='{deviceId}', before='{beforeId}', after='{afterId}'.");
                }

                return multimediaSucceeded && defaultChanged;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", $"Failed to switch default output device: {ex.Message}");
                return false;
            }
            finally
            {
                if (uninitializeCom)
                {
                    CoUninitialize();
                }
            }
        }

        private static string GetDefaultRenderEndpointId(MMDeviceEnumerator enumerator)
        {
            try
            {
                using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                return endpoint.ID;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", "Could not read the default multimedia render endpoint.", ex);
                return "";
            }
        }

        private static int SetDefaultEndpointWithFallback(string deviceId, ERole role)
        {
            int policyConfigHr;
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                try
                {
                    policyConfigHr = policy.SetDefaultEndpoint(deviceId, role);
                }
                finally
                {
                    if (Marshal.IsComObject(policy)) Marshal.FinalReleaseComObject(policy);
                }
                FileLogger.Info("AudioManager", $"IPolicyConfig.SetDefaultEndpoint(role={role}) HRESULT=0x{policyConfigHr:X8}.");
                if (policyConfigHr >= 0) return policyConfigHr;
            }
            catch (Exception ex)
            {
                policyConfigHr = Marshal.GetHRForException(ex);
                FileLogger.Warning("AudioManager", $"IPolicyConfig activation/call failed for role={role}, HRESULT=0x{policyConfigHr:X8}; trying the KDE-compatible Vista interface.", ex);
            }

            int vistaHr;
            try
            {
                var policyVista = (IPolicyConfigVista)new PolicyConfigVistaClient();
                try
                {
                    vistaHr = policyVista.SetDefaultEndpoint(deviceId, role);
                }
                finally
                {
                    if (Marshal.IsComObject(policyVista)) Marshal.FinalReleaseComObject(policyVista);
                }
                FileLogger.Info("AudioManager", $"IPolicyConfigVista.SetDefaultEndpoint(role={role}) HRESULT=0x{vistaHr:X8}.");
                return vistaHr;
            }
            catch (Exception ex)
            {
                vistaHr = Marshal.GetHRForException(ex);
                FileLogger.Error("AudioManager", $"IPolicyConfigVista activation/call failed for role={role}, HRESULT=0x{vistaHr:X8}.", ex);
                return vistaHr;
            }
        }

        private void OnAudioEndpointNotification(string reason, string? endpointId = null)
        {
            FileLogger.Info("AudioManager", $"Audio endpoint notification: {reason}; endpointId='{endpointId ?? ""}'. Refresh queued.");
            // The callback may arrive on an arbitrary COM thread. VolumePlugin coalesces this
            // event on a timer and performs socket broadcasts from its worker callback.
            VolumeChanged?.Invoke();
        }

        private sealed class AudioEndpointNotificationClient : IMMNotificationClient
        {
            private readonly AudioManager _owner;

            public AudioEndpointNotificationClient(AudioManager owner) => _owner = owner;

            public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
                _owner.OnAudioEndpointNotification($"state={newState}", deviceId);

            public void OnDeviceAdded(string deviceId) => _owner.OnAudioEndpointNotification("added", deviceId);

            public void OnDeviceRemoved(string deviceId) => _owner.OnAudioEndpointNotification("removed", deviceId);

            public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
            {
                if (flow == DataFlow.Render)
                    _owner.OnAudioEndpointNotification($"default changed for {role}", defaultDeviceId);
            }

            public void OnPropertyValueChanged(string deviceId, PropertyKey key) =>
                _owner.OnAudioEndpointNotification($"property changed ({key})", deviceId);
        }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigClient { }

        [ComImport, Guid("294935CE-F637-4E7C-A41B-AB255460B862")]
        private class PolicyConfigVistaClient { }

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

        [ComImport, Guid("568B9108-44BF-40B4-9006-86AFE5B5A620"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfigVista
        {
            [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr format);
            [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int defaultFormat, IntPtr format);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int defaultPeriod, IntPtr defaultValue, IntPtr minimumValue);
            [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr period);
            [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
            [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
            [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ERole role);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceName, int visible);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        public void Dispose()
        {
            try
            {
                _deviceEnumerator.UnregisterEndpointNotificationCallback(_endpointNotificationClient);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("AudioManager", "Could not unregister Windows audio endpoint notifications.", ex);
            }
            _deviceEnumerator.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
