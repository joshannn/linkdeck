using System.Drawing;
using System.Windows.Forms;

namespace LinkDeck.App.Forms;

internal sealed class BrowserMediaSetupForm : LinkDeckForm
{
    public BrowserMediaSetupForm(string setupToken, string extensionFolder)
    {
        Text = "LinkDeck Browser Media Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(640, 310);

        var header = new Label
        {
            Text = "Connect Chromium browser tabs to LinkDeck",
            Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(20, 18)
        };
        Controls.Add(header);

        var instructions = new Label
        {
            Text = "Load the unpacked extension folder in Chrome or Edge, open its Options page, and paste this token. LinkDeck accepts the extension's fixed origin on the local PC only.",
            Location = new Point(20, 52),
            Size = new Size(600, 50)
        };
        Controls.Add(instructions);

        var tokenLabel = new Label { Text = "This PC's browser token", AutoSize = true, Location = new Point(20, 112) };
        Controls.Add(tokenLabel);
        var tokenBox = new TextBox
        {
            Text = setupToken,
            ReadOnly = true,
            UseSystemPasswordChar = true,
            Location = new Point(20, 136),
            Size = new Size(480, 28)
        };
        Controls.Add(tokenBox);
        var copyToken = new Button { Text = "Copy token", Location = new Point(510, 134), Size = new Size(110, 32) };
        copyToken.Click += (_, _) =>
        {
            Clipboard.SetText(setupToken);
            MessageBox.Show(this, "Token copied. Paste it into the extension's Options page.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Controls.Add(copyToken);

        var folderLabel = new Label { Text = "Unpacked extension folder", AutoSize = true, Location = new Point(20, 184) };
        Controls.Add(folderLabel);
        var folderBox = new TextBox
        {
            Text = extensionFolder,
            ReadOnly = true,
            Location = new Point(20, 208),
            Size = new Size(480, 28)
        };
        Controls.Add(folderBox);
        var copyFolder = new Button { Text = "Copy path", Location = new Point(510, 206), Size = new Size(110, 32) };
        copyFolder.Click += (_, _) =>
        {
            Clipboard.SetText(extensionFolder);
            MessageBox.Show(this, "Extension folder path copied.", "LinkDeck", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Controls.Add(copyFolder);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Location = new Point(520, 260), Size = new Size(100, 30) };
        Controls.Add(close);
        CancelButton = close;
    }
}
