using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Protocol;
using LinkDeck.Core.Plugins;

namespace LinkDeck.App.Forms
{
    public partial class MediaFlyout : LinkDeckForm
    {
        private readonly MediaPlugin _mediaPlugin;
        private readonly VolumePlugin _volumePlugin;
        internal DeviceConnection Peer { get; }
        private string? _activeDeviceId => Peer.RemoteDeviceId;
        private bool _isPlaying = false;
        private long _durationMs = 0;

        public MediaFlyout(MediaPlugin mediaPlugin, VolumePlugin volumePlugin, DeviceConnection peer)
        {
            InitializeComponent();
            _mediaPlugin = mediaPlugin ?? throw new ArgumentNullException(nameof(mediaPlugin));
            _volumePlugin = volumePlugin ?? throw new ArgumentNullException(nameof(volumePlugin));
            Peer = peer;
            Text = $"Phone media · {peer.RemoteDeviceName ?? "Phone"}";

            // Position flyout in the lower-right above the system taskbar
            var workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(workingArea.Right - Width - 10, workingArea.Bottom - Height - 10);

            lblArtist.Text = lblAlbum.Text = string.Empty;
            trackBarSeek.Enabled = false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _mediaPlugin.PhoneMediaStateChanged += OnPhoneMediaStateChanged;
            _volumePlugin.PhoneVolumeChanged += OnPhoneVolumeChanged;

            if (_mediaPlugin.GetPhoneMediaState(Peer) is { } state)
            {
                UpdateUiWithState(state);
            }

            if (_volumePlugin.GetPhoneVolumeStreams(Peer) is { } streams)
            {
                trackBarVolume.Value = Math.Clamp(streams.Media, 0, 100);
            }
        }

        private void OnPhoneMediaStateChanged(DeviceConnection source, MediaStateSnapshot state)
        {
            if (!ReferenceEquals(source, Peer) || IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => UpdateUiWithState(state)));
            }
            else
            {
                UpdateUiWithState(state);
            }
        }

        private void UpdateUiWithState(MediaStateSnapshot state)
        {
            lblTitle.Text = string.IsNullOrEmpty(state.Title) ? "No Media Playing" : state.Title;
            lblArtist.Text = state.Artist;
            lblAlbum.Text = state.Album;

            _isPlaying = state.IsPlaying;
            btnPlayPause.Text = _isPlaying ? "⏸" : "▶";

            _durationMs = state.DurationMs;
            trackBarSeek.Enabled = _durationMs > 0;
            if (_durationMs > 0)
            {
                trackBarSeek.Maximum = 1000;
                int progress = (int)((state.PositionMs * 1000L) / _durationMs);
                trackBarSeek.Value = Math.Clamp(progress, 0, 1000);
                lblPosition.Text = FormatTime(state.PositionMs);
                lblDuration.Text = FormatTime(state.DurationMs);
            }
            else
            {
                trackBarSeek.Value = 0;
                lblPosition.Text = "0:00";
                lblDuration.Text = "0:00";
            }
        }

        private void OnPhoneVolumeChanged(DeviceConnection source, PhoneVolumeStreams streams)
        {
            if (!ReferenceEquals(source, Peer) || IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => trackBarVolume.Value = Math.Clamp(streams.Media, 0, 100)));
            }
            else
            {
                trackBarVolume.Value = Math.Clamp(streams.Media, 0, 100);
            }
        }

        private static string FormatTime(long ms)
        {
            var ts = TimeSpan.FromMilliseconds(ms);
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes}:{ts.Seconds:D2}";
        }

        private void btnPlayPause_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _mediaPlugin.SendCommandToPhone(_activeDeviceId, _isPlaying ? "pause" : "play");
            }
        }

        private void btnNext_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _mediaPlugin.SendCommandToPhone(_activeDeviceId, "next");
            }
        }

        private void btnPrev_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _mediaPlugin.SendCommandToPhone(_activeDeviceId, "previous");
            }
        }

        private void btnStop_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _mediaPlugin.SendCommandToPhone(_activeDeviceId, "stop");
            }
        }

        private void trackBarSeek_Scroll(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null && _durationMs > 0)
            {
                long targetMs = (trackBarSeek.Value * _durationMs) / 1000L;
                _mediaPlugin.SendCommandToPhone(_activeDeviceId, "seek", targetMs);
            }
        }

        private void trackBarVolume_Scroll(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _volumePlugin.SetPhoneVolumeStream(_activeDeviceId, "media", trackBarVolume.Value);
            }
        }

        private void btnRingerNormal_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _volumePlugin.SetPhoneVolumeStream(_activeDeviceId, "ring", 100, "normal");
            }
        }

        private void btnRingerVibrate_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _volumePlugin.SetPhoneVolumeStream(_activeDeviceId, "ring", 0, "vibrate");
            }
        }

        private void btnRingerSilent_Click(object? sender, EventArgs e)
        {
            if (_activeDeviceId != null)
            {
                _volumePlugin.SetPhoneVolumeStream(_activeDeviceId, "ring", 0, "silent");
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _mediaPlugin.PhoneMediaStateChanged -= OnPhoneMediaStateChanged;
            _volumePlugin.PhoneVolumeChanged -= OnPhoneVolumeChanged;
            base.OnFormClosing(e);
        }
    }
}
