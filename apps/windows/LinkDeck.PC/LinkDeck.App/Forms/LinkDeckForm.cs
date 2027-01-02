using System.Drawing;
using System.Windows.Forms;

namespace LinkDeck.App.Forms;

// WinForms uses its own default window icon even when the executable has an ICO.
public class LinkDeckForm : Form
{
    public LinkDeckForm() => Icon = LinkDeckIcons.App;
}

internal static class LinkDeckIcons
{
    // Shared for the process lifetime. Read from the assembly even in single-file builds.
    internal static readonly Icon App = Load("linkdeck", SystemInformation.IconSize);
    internal static readonly Icon Connected = Load("tray_connected", SystemInformation.SmallIconSize);
    internal static readonly Icon Disconnected = Load("tray_disconnected", SystemInformation.SmallIconSize);
    internal static readonly Icon Pairing = Load("tray_pairing", SystemInformation.SmallIconSize);

    private static Icon Load(string name, Size size)
    {
        var assembly = typeof(LinkDeckIcons).Assembly;
        using var stream = assembly.GetManifestResourceStream($"LinkDeck.App.Resources.{name}.ico");
        if (stream != null) return new Icon(stream, size);
        return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
    }
}
