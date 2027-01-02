using System.Drawing;
using System.Windows.Forms;

namespace LinkDeck.App.Forms;

internal sealed class ShareApprovalForm : LinkDeckForm
{
    private readonly CheckBox _remember = new() { AutoSize = true, Text = "Remember screen sharing both ways for this pairing" };
    private readonly CheckBox _audio = new() { AutoSize = true, Text = "Include all PC output audio, including other apps" };
    public bool Remember => _remember.Checked;
    public bool Audio => _audio.Checked;

    public ShareApprovalForm(string name, bool desktop, bool audioRequested)
    {
        Text = "LinkDeck · Screen sharing";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(16) };
        stack.Controls.Add(new Label { Text = desktop ? $"Let {name} view this PC?" : $"View the screen of {name}?",
            AutoSize = true, MaximumSize = new Size(400, 100), UseMnemonic = false });
        stack.Controls.Add(new Label { Text = "Touch control starts off. Manage saved choices in Device privacy.", AutoSize = true });
        if (!desktop && audioRequested)
            stack.Controls.Add(new Label { Text = "Includes supported phone sound on this PC.", AutoSize = true });
        if (desktop && audioRequested)
        {
            stack.Controls.Add(_audio);
            _remember.Text = "Remember screen sharing both ways and this audio choice";
        }
        stack.Controls.Add(_remember);
        var row = new FlowLayoutPanel { AutoSize = true };
        var deny = new Button { Text = "Decline", DialogResult = DialogResult.Cancel };
        row.Controls.Add(deny);
        row.Controls.Add(new Button { Text = "Allow", DialogResult = DialogResult.OK });
        CancelButton = deny;
        stack.Controls.Add(row);
        Controls.Add(stack);
        var timer = new System.Windows.Forms.Timer { Interval = 28000 };
        timer.Tick += (_, _) => Close();
        Shown += (_, _) => timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }
}
