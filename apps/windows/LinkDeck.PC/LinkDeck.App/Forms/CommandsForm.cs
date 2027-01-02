using System;
using System.Windows.Forms;

namespace LinkDeck.App.Forms
{
    public partial class CommandsForm : LinkDeckForm
    {
        public string CommandName { get; private set; } = "";
        public string CommandLine { get; private set; } = "";

        public CommandsForm()
        {
            InitializeComponent();
        }

        private void btnBrowse_Click(object? sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog
            {
                Filter = "Executables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All Files (*.*)|*.*",
                Title = "Select Application / Script"
            };
            if (ofd.ShowDialog(this) == DialogResult.OK)
            {
                txtCommand.Text = ofd.FileName;
                if (string.IsNullOrWhiteSpace(txtName.Text))
                {
                    txtName.Text = System.IO.Path.GetFileNameWithoutExtension(ofd.FileName);
                }
            }
        }

        private void btnOk_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtName.Text) || string.IsNullOrWhiteSpace(txtCommand.Text))
            {
                MessageBox.Show(this, "Please provide both a name and an executable command.", "Validation Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            CommandName = txtName.Text.Trim();
            CommandLine = txtCommand.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void btnCancel_Click(object? sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }
}
