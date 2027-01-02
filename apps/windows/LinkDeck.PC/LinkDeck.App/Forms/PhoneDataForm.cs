using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;

namespace LinkDeck.App.Forms
{
    /// <summary>On-demand viewer for call history and SMS stored on a paired Android phone.</summary>
    public sealed class PhoneDataForm : LinkDeckForm
    {
        private readonly PhonePlugin _phonePlugin;
        private readonly DeviceConnection _source;
        private readonly ListView _calls = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        private readonly ListBox _conversations = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly ListBox _messages = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly TextBox _recipient = new() { Width = 190, PlaceholderText = "Phone number" };
        private readonly TextBox _messageText = new() { Multiline = true, Height = 54, Width = 420, ScrollBars = ScrollBars.Vertical };
        private readonly Label _status = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(8, 8, 0, 0) };

        public PhoneDataForm(PhonePlugin phonePlugin, DeviceConnection source, string deviceName)
        {
            _phonePlugin = phonePlugin ?? throw new ArgumentNullException(nameof(phonePlugin));
            _source = source;
            Text = $"LinkDeck — Phone data: {deviceName}";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(780, 480);
            Size = new Size(980, 640);
            BuildLayout();

            _phonePlugin.SmsListUpdated += OnSmsListUpdated;
            _phonePlugin.CallLogUpdated += OnCallLogUpdated;
            _phonePlugin.PhoneDataRequestFailed += OnPhoneDataRequestFailed;
            _phonePlugin.SmsStatusReceived += OnSmsStatusReceived;
            Shown += (_, _) => RefreshPhoneData();
            FormClosed += (_, _) => Unsubscribe();
        }

        private void BuildLayout()
        {
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var callsTab = new TabPage("Call history");
            var messagesTab = new TabPage("Messages");
            tabs.TabPages.Add(callsTab);
            tabs.TabPages.Add(messagesTab);

            _calls.Columns.Add("When", 170);
            _calls.Columns.Add("Name", 210);
            _calls.Columns.Add("Number", 170);
            _calls.Columns.Add("Type", 100);
            _calls.Columns.Add("Duration", 90);

            var callsPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
            var refreshCalls = new Button { Text = "Refresh call history", AutoSize = true };
            refreshCalls.Click += (_, _) => _phonePlugin.RequestCallLogList(_source);
            var callsToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, FlowDirection = FlowDirection.LeftToRight };
            callsToolbar.Controls.Add(refreshCalls);
            callsToolbar.Controls.Add(_status);
            callsPanel.Controls.Add(_calls);
            callsPanel.Controls.Add(callsToolbar);
            callsTab.Controls.Add(callsPanel);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 270, Padding = new Padding(8) };
            split.Panel1.Controls.Add(_conversations);
            split.Panel1MinSize = 180;

            var messagesPanel = new Panel { Dock = DockStyle.Fill };
            var composer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 100,
                Padding = new Padding(4),
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight
            };
            var send = new Button { Text = "Send SMS", AutoSize = true, Height = 44 };
            send.Click += (_, _) => SendMessage();
            composer.Controls.Add(_recipient);
            composer.Controls.Add(_messageText);
            composer.Controls.Add(send);
            messagesPanel.Controls.Add(_messages);
            messagesPanel.Controls.Add(composer);
            split.Panel2.Controls.Add(messagesPanel);
            messagesTab.Controls.Add(split);

            _conversations.DisplayMember = nameof(SmsConversation.DisplayText);
            _conversations.SelectedIndexChanged += (_, _) => ShowSelectedConversation();

            var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            var refreshAll = new Button { Text = "Refresh phone data", AutoSize = true };
            refreshAll.Click += (_, _) => RefreshPhoneData();
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.LeftToRight };
            footer.Controls.Add(refreshAll);
            footer.Controls.Add(new Label
            {
                AutoSize = true,
                Padding = new Padding(8, 8, 0, 0),
                Text = "Call history and message contents are fetched only when this window is opened or refreshed."
            });
            root.Controls.Add(tabs);
            root.Controls.Add(footer);
            Controls.Add(root);
        }

        private void RefreshPhoneData()
        {
            _status.Text = "Loading phone data…";
            _phonePlugin.RequestCallLogList(_source);
            _phonePlugin.RequestSmsList(_source);
        }

        private void OnCallLogUpdated(DeviceConnection source, List<PhoneCallRecord> calls) => PostToUi(() =>
        {
            if (!ReferenceEquals(source, _source) || !PhonePlugin.CanReceive(source)) return;
            _calls.BeginUpdate();
            _calls.Items.Clear();
            foreach (var call in calls)
            {
                var when = call.DateMs > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(call.DateMs).LocalDateTime.ToString("g")
                    : "Unknown";
                var duration = TimeSpan.FromSeconds(Math.Max(0, call.DurationSeconds));
                var item = new ListViewItem(when);
                item.SubItems.Add(call.Name);
                item.SubItems.Add(call.Number);
                item.SubItems.Add(call.Type);
                item.SubItems.Add(duration.ToString(duration.TotalHours >= 1 ? "h\\:mm\\:ss" : "m\\:ss"));
                _calls.Items.Add(item);
            }
            _calls.EndUpdate();
            _status.Text = $"{calls.Count} calls received";
        });

        private void OnSmsListUpdated(DeviceConnection source, List<SmsConversation> conversations) => PostToUi(() =>
        {
            if (!ReferenceEquals(source, _source) || !PhonePlugin.CanReceive(source)) return;
            var selectedNumber = (_conversations.SelectedItem as SmsConversation)?.Number;
            _conversations.DataSource = null;
            _conversations.DataSource = conversations;
            var restoreIndex = conversations.FindIndex(item => item.Number == selectedNumber);
            if (conversations.Count > 0) _conversations.SelectedIndex = restoreIndex >= 0 ? restoreIndex : 0;
            else
            {
                _messages.Items.Clear();
                _status.Text = "No SMS conversations found";
            }
        });

        private void ShowSelectedConversation()
        {
            if (_conversations.SelectedItem is not SmsConversation conversation) return;
            _recipient.Text = conversation.Number;
            _messages.BeginUpdate();
            _messages.Items.Clear();
            foreach (var message in conversation.Messages.OrderBy(message => message.DateMs))
            {
                var time = message.DateMs > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(message.DateMs).LocalDateTime.ToString("g")
                    : "";
                _messages.Items.Add($"{(message.IsIncoming ? "Phone" : "Sent")}  {time}\r\n{message.Text}");
            }
            _messages.EndUpdate();
            if (_messages.Items.Count > 0) _messages.TopIndex = _messages.Items.Count - 1;
        }

        private void SendMessage()
        {
            var number = _recipient.Text.Trim();
            var text = _messageText.Text.Trim();
            if (number.Length == 0 || text.Length == 0)
            {
                MessageBox.Show(this, "Enter a phone number and message first.", "Send SMS", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!_phonePlugin.SendSms(_source, number, text))
            {
                _status.Text = "SMS not sent. Check the connection and phone permissions.";
                return;
            }
            _messageText.Clear();
            _status.Text = "SMS send request sent to the phone…";
        }

        private void OnPhoneDataRequestFailed(DeviceConnection source, string dataType, string reason) => PostToUi(() =>
        {
            if (!ReferenceEquals(source, _source) || !PhonePlugin.CanReceive(source)) return;
            _status.Text = $"Could not load {dataType.ToLowerInvariant()} ({reason})";
            if (reason == "error_permission_denied")
            {
                MessageBox.Show(this,
                    $"LinkDeck needs Android permission to read {dataType.ToLowerInvariant()}. Grant it in LinkDeck Settings on the phone, then refresh.",
                    "Phone permission required", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        });

        private void OnSmsStatusReceived(DeviceConnection source, string number, string status) => PostToUi(() =>
        {
            if (!ReferenceEquals(source, _source) || !PhonePlugin.CanReceive(source)) return;
            _status.Text = status == "sent" ? $"SMS sent to {number}" : $"SMS status: {status}";
            if (status != "sent")
                MessageBox.Show(this, $"The phone could not send the SMS ({status}).", "SMS status", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });

        private void PostToUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }

        private void Unsubscribe()
        {
            _phonePlugin.SmsListUpdated -= OnSmsListUpdated;
            _phonePlugin.CallLogUpdated -= OnCallLogUpdated;
            _phonePlugin.PhoneDataRequestFailed -= OnPhoneDataRequestFailed;
            _phonePlugin.SmsStatusReceived -= OnSmsStatusReceived;
        }
    }
}
