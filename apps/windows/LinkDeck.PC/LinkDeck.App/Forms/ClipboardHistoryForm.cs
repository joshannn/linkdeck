using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LinkDeck.Core.Config;
using LinkDeck.Core.Plugins;

namespace LinkDeck.App.Forms;

internal sealed class ClipboardHistoryForm : LinkDeckForm
{
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly ComboBox _phones = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _clear = new() { Dock = DockStyle.Bottom, Height = 36, Text = "Clear history for this phone" };
    private readonly DeviceStore _store;
    private readonly ClipboardPlugin _plugin;
    private ClipboardHistoryItem[] _visible = [];

    internal ClipboardHistoryForm(DeviceStore store, ClipboardPlugin plugin)
    {
        _store = store;
        _plugin = plugin;
        Text = "LinkDeck · Clipboard history";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(440, 300);
        ClientSize = new Size(580, 390);
        Padding = new Padding(14);
        Controls.Add(_list);
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 36, TextAlign = ContentAlignment.MiddleLeft,
            Text = "Last 30 text items · Kept in memory for one hour" });
        Controls.Add(_phones);
        Controls.Add(_clear);
        _phones.Format += (_, e) =>
        {
            if (e.ListItem is PairedDevice phone) e.Value = $"{phone.DeviceName} · {phone.DeviceId}";
        };
        _phones.FormattingEnabled = true;
        foreach (var phone in store.GetAll()) _phones.Items.Add(phone);
        _phones.SelectedIndexChanged += (_, _) => RefreshHistory();
        if (_phones.Items.Count == 1) _phones.SelectedIndex = 0;
        _clear.Click += (_, _) =>
        {
            if (_phones.SelectedItem is PairedDevice phone) plugin.ClearHistory(phone);
            RefreshHistory();
        };
        RefreshHistory();
        _refresh.Tick += (_, _) => RefreshHistory();
        _refresh.Start();
    }

    private void RefreshHistory()
    {
        var phone = _phones.SelectedItem as PairedDevice;
        var trusted = phone != null && _store.Get(phone.DeviceId)?.CertFingerprint == phone.CertFingerprint;
        ClipboardHistoryItem[] items = trusted ? _plugin.GetHistory(phone!).ToArray() : [];
        if (_list.Items.Count > 0 && items.Length > 0 && items.SequenceEqual(_visible)) return;
        _visible = items;
        _clear.Enabled = items.Length > 0;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in items)
        {
            string preview = item.Text[..Math.Min(item.Text.Length, 140)].ReplaceLineEndings(" ");
            _list.Items.Add($"{item.Timestamp:T}   {(item.IsFromRemote ? "From phone" : item.Delivered ? "Copied on phone" : "Queued · unconfirmed")}   {preview}");
        }
        if (items.Length == 0)
            _list.Items.Add(trusted ? "No recent text for this phone." : "Select a paired phone.");
        _list.EndUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
