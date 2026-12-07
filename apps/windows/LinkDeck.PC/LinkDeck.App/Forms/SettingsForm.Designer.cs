namespace LinkDeck.App.Forms
{
    partial class SettingsForm
    {
        private System.ComponentModel.IContainer components = null;
        private System.Windows.Forms.TabControl tabControl;
        private System.Windows.Forms.TabPage tabGeneral;
        private System.Windows.Forms.TabPage tabDevices;
        private System.Windows.Forms.TabPage tabPlugins;
        private System.Windows.Forms.TabPage tabSharedFolders;
        private System.Windows.Forms.TabPage tabCommands;
        private System.Windows.Forms.TabPage tabLogs;
        private System.Windows.Forms.TabPage tabFirewall;

        // General
        private System.Windows.Forms.Label lblDeviceName;
        private System.Windows.Forms.TextBox txtDeviceName;
        private System.Windows.Forms.Label lblDeviceId;
        private System.Windows.Forms.TextBox txtDeviceId;
        private System.Windows.Forms.CheckBox chkStartWithWindows;
        private System.Windows.Forms.Label lblReceiveFolder;
        private System.Windows.Forms.TextBox txtReceiveFolder;
        private System.Windows.Forms.Button btnBrowseReceive;
        private System.Windows.Forms.CheckBox chkAutoClipboard;
        private System.Windows.Forms.CheckBox chkConfirmPower;
        private System.Windows.Forms.Button btnSaveGeneral;

        // Devices
        private System.Windows.Forms.ListView lvDevices;
        private System.Windows.Forms.Button btnUnpair;
        private System.Windows.Forms.Button btnPing;
        private System.Windows.Forms.Label lblManualConnect;
        private System.Windows.Forms.TextBox txtManualHost;
        private System.Windows.Forms.TextBox txtManualPort;
        private System.Windows.Forms.Button btnManualConnect;

        // Plugins
        private System.Windows.Forms.CheckedListBox clbPlugins;
        private System.Windows.Forms.Button btnSavePlugins;

        // Shared Folders
        private System.Windows.Forms.ListBox lbSharedFolders;
        private System.Windows.Forms.Button btnAddFolder;
        private System.Windows.Forms.Button btnRemoveFolder;

        // Commands
        private System.Windows.Forms.ListView lvCommands;
        private System.Windows.Forms.Button btnAddCommand;
        private System.Windows.Forms.Button btnDeleteCommand;

        // Logs
        private System.Windows.Forms.TextBox txtLogs;
        private System.Windows.Forms.Button btnRefreshLogs;
        private System.Windows.Forms.Button btnClearLogs;

        // Firewall
        private System.Windows.Forms.Label lblFirewallStatus;
        private System.Windows.Forms.Button btnAddFirewallRules;
        private System.Windows.Forms.TextBox txtFirewallCommands;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            this.tabControl = new System.Windows.Forms.TabControl();
            this.tabGeneral = new System.Windows.Forms.TabPage();
            this.btnSaveGeneral = new System.Windows.Forms.Button();
            this.chkConfirmPower = new System.Windows.Forms.CheckBox();
            this.chkAutoClipboard = new System.Windows.Forms.CheckBox();
            this.btnBrowseReceive = new System.Windows.Forms.Button();
            this.txtReceiveFolder = new System.Windows.Forms.TextBox();
            this.lblReceiveFolder = new System.Windows.Forms.Label();
            this.chkStartWithWindows = new System.Windows.Forms.CheckBox();
            this.txtDeviceId = new System.Windows.Forms.TextBox();
            this.lblDeviceId = new System.Windows.Forms.Label();
            this.txtDeviceName = new System.Windows.Forms.TextBox();
            this.lblDeviceName = new System.Windows.Forms.Label();
            this.tabDevices = new System.Windows.Forms.TabPage();
            this.btnManualConnect = new System.Windows.Forms.Button();
            this.txtManualPort = new System.Windows.Forms.TextBox();
            this.txtManualHost = new System.Windows.Forms.TextBox();
            this.lblManualConnect = new System.Windows.Forms.Label();
            this.btnPing = new System.Windows.Forms.Button();
            this.btnUnpair = new System.Windows.Forms.Button();
            this.lvDevices = new System.Windows.Forms.ListView();
            this.tabPlugins = new System.Windows.Forms.TabPage();
            this.btnSavePlugins = new System.Windows.Forms.Button();
            this.clbPlugins = new System.Windows.Forms.CheckedListBox();
            this.tabSharedFolders = new System.Windows.Forms.TabPage();
            this.btnRemoveFolder = new System.Windows.Forms.Button();
            this.btnAddFolder = new System.Windows.Forms.Button();
            this.lbSharedFolders = new System.Windows.Forms.ListBox();
            this.tabCommands = new System.Windows.Forms.TabPage();
            this.btnDeleteCommand = new System.Windows.Forms.Button();
            this.btnAddCommand = new System.Windows.Forms.Button();
            this.lvCommands = new System.Windows.Forms.ListView();
            this.tabLogs = new System.Windows.Forms.TabPage();
            this.btnClearLogs = new System.Windows.Forms.Button();
            this.btnRefreshLogs = new System.Windows.Forms.Button();
            this.txtLogs = new System.Windows.Forms.TextBox();
            this.tabFirewall = new System.Windows.Forms.TabPage();
            this.txtFirewallCommands = new System.Windows.Forms.TextBox();
            this.btnAddFirewallRules = new System.Windows.Forms.Button();
            this.lblFirewallStatus = new System.Windows.Forms.Label();
            this.tabControl.SuspendLayout();
            this.tabGeneral.SuspendLayout();
            this.tabDevices.SuspendLayout();
            this.tabPlugins.SuspendLayout();
            this.tabSharedFolders.SuspendLayout();
            this.tabCommands.SuspendLayout();
            this.tabLogs.SuspendLayout();
            this.tabFirewall.SuspendLayout();
            this.SuspendLayout();
            // 
            // tabControl
            // 
            this.tabControl.Controls.Add(this.tabGeneral);
            this.tabControl.Controls.Add(this.tabDevices);
            this.tabControl.Controls.Add(this.tabPlugins);
            this.tabControl.Controls.Add(this.tabSharedFolders);
            this.tabControl.Controls.Add(this.tabCommands);
            this.tabControl.Controls.Add(this.tabLogs);
            this.tabControl.Controls.Add(this.tabFirewall);
            this.tabControl.Dock = System.Windows.Forms.DockStyle.Fill;
            this.tabControl.Font = new System.Drawing.Font("Segoe UI", 9.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.tabControl.Location = new System.Drawing.Point(0, 0);
            this.tabControl.Name = "tabControl";
            this.tabControl.SelectedIndex = 0;
            this.tabControl.Size = new System.Drawing.Size(650, 420);
            this.tabControl.TabIndex = 0;
            // 
            // tabGeneral
            // 
            this.tabGeneral.Controls.Add(this.btnSaveGeneral);
            this.tabGeneral.Controls.Add(this.chkConfirmPower);
            this.tabGeneral.Controls.Add(this.chkAutoClipboard);
            this.tabGeneral.Controls.Add(this.btnBrowseReceive);
            this.tabGeneral.Controls.Add(this.txtReceiveFolder);
            this.tabGeneral.Controls.Add(this.lblReceiveFolder);
            this.tabGeneral.Controls.Add(this.chkStartWithWindows);
            this.tabGeneral.Controls.Add(this.txtDeviceId);
            this.tabGeneral.Controls.Add(this.lblDeviceId);
            this.tabGeneral.Controls.Add(this.txtDeviceName);
            this.tabGeneral.Controls.Add(this.lblDeviceName);
            this.tabGeneral.Location = new System.Drawing.Point(4, 25);
            this.tabGeneral.Name = "tabGeneral";
            this.tabGeneral.Padding = new System.Windows.Forms.Padding(15);
            this.tabGeneral.Size = new System.Drawing.Size(642, 391);
            this.tabGeneral.TabIndex = 0;
            this.tabGeneral.Text = "General";
            this.tabGeneral.UseVisualStyleBackColor = true;
            // 
            // btnSaveGeneral
            // 
            this.btnSaveGeneral.Location = new System.Drawing.Point(20, 275);
            this.btnSaveGeneral.Name = "btnSaveGeneral";
            this.btnSaveGeneral.Size = new System.Drawing.Size(120, 32);
            this.btnSaveGeneral.TabIndex = 10;
            this.btnSaveGeneral.Text = "Save Settings";
            this.btnSaveGeneral.UseVisualStyleBackColor = true;
            this.btnSaveGeneral.Click += new System.EventHandler(this.btnSaveGeneral_Click);
            // 
            // chkConfirmPower
            // 
            this.chkConfirmPower.AutoSize = true;
            this.chkConfirmPower.Location = new System.Drawing.Point(20, 235);
            this.chkConfirmPower.Name = "chkConfirmPower";
            this.chkConfirmPower.Size = new System.Drawing.Size(326, 21);
            this.chkConfirmPower.TabIndex = 9;
            this.chkConfirmPower.Text = "Show warning countdown before power commands";
            this.chkConfirmPower.UseVisualStyleBackColor = true;
            // 
            // chkAutoClipboard
            // 
            this.chkAutoClipboard.AutoSize = true;
            this.chkAutoClipboard.Location = new System.Drawing.Point(20, 205);
            this.chkAutoClipboard.Name = "chkAutoClipboard";
            this.chkAutoClipboard.Size = new System.Drawing.Size(268, 21);
            this.chkAutoClipboard.TabIndex = 8;
            this.chkAutoClipboard.Text = "Automatic two-way clipboard sync (text)";
            this.chkAutoClipboard.UseVisualStyleBackColor = true;
            // 
            // btnBrowseReceive
            // 
            this.btnBrowseReceive.Location = new System.Drawing.Point(520, 163);
            this.btnBrowseReceive.Name = "btnBrowseReceive";
            this.btnBrowseReceive.Size = new System.Drawing.Size(85, 27);
            this.btnBrowseReceive.TabIndex = 7;
            this.btnBrowseReceive.Text = "Browse...";
            this.btnBrowseReceive.UseVisualStyleBackColor = true;
            this.btnBrowseReceive.Click += new System.EventHandler(this.btnBrowseReceive_Click);
            // 
            // txtReceiveFolder
            // 
            this.txtReceiveFolder.Location = new System.Drawing.Point(20, 165);
            this.txtReceiveFolder.Name = "txtReceiveFolder";
            this.txtReceiveFolder.Size = new System.Drawing.Size(490, 24);
            this.txtReceiveFolder.TabIndex = 6;
            // 
            // lblReceiveFolder
            // 
            this.lblReceiveFolder.AutoSize = true;
            this.lblReceiveFolder.Location = new System.Drawing.Point(20, 145);
            this.lblReceiveFolder.Name = "lblReceiveFolder";
            this.lblReceiveFolder.Size = new System.Drawing.Size(142, 17);
            this.lblReceiveFolder.TabIndex = 5;
            this.lblReceiveFolder.Text = "Received Files Folder:";
            // 
            // chkStartWithWindows
            // 
            this.chkStartWithWindows.AutoSize = true;
            this.chkStartWithWindows.Location = new System.Drawing.Point(20, 115);
            this.chkStartWithWindows.Name = "chkStartWithWindows";
            this.chkStartWithWindows.Size = new System.Drawing.Size(142, 21);
            this.chkStartWithWindows.TabIndex = 4;
            this.chkStartWithWindows.Text = "Start with Windows";
            this.chkStartWithWindows.UseVisualStyleBackColor = true;
            // 
            // txtDeviceId
            // 
            this.txtDeviceId.Location = new System.Drawing.Point(20, 80);
            this.txtDeviceId.Name = "txtDeviceId";
            this.txtDeviceId.ReadOnly = true;
            this.txtDeviceId.Size = new System.Drawing.Size(490, 24);
            this.txtDeviceId.TabIndex = 3;
            // 
            // lblDeviceId
            // 
            this.lblDeviceId.AutoSize = true;
            this.lblDeviceId.Location = new System.Drawing.Point(20, 60);
            this.lblDeviceId.Name = "lblDeviceId";
            this.lblDeviceId.Size = new System.Drawing.Size(68, 17);
            this.lblDeviceId.TabIndex = 2;
            this.lblDeviceId.Text = "Device ID:";
            // 
            // txtDeviceName
            // 
            this.txtDeviceName.Location = new System.Drawing.Point(20, 30);
            this.txtDeviceName.Name = "txtDeviceName";
            this.txtDeviceName.Size = new System.Drawing.Size(490, 24);
            this.txtDeviceName.TabIndex = 1;
            // 
            // lblDeviceName
            // 
            this.lblDeviceName.AutoSize = true;
            this.lblDeviceName.Location = new System.Drawing.Point(20, 10);
            this.lblDeviceName.Name = "lblDeviceName";
            this.lblDeviceName.Size = new System.Drawing.Size(89, 17);
            this.lblDeviceName.TabIndex = 0;
            this.lblDeviceName.Text = "Device Name:";
            // 
            // tabDevices
            // 
            this.tabDevices.Controls.Add(this.btnManualConnect);
            this.tabDevices.Controls.Add(this.txtManualPort);
            this.tabDevices.Controls.Add(this.txtManualHost);
            this.tabDevices.Controls.Add(this.lblManualConnect);
            this.tabDevices.Controls.Add(this.btnPing);
            this.tabDevices.Controls.Add(this.btnUnpair);
            this.tabDevices.Controls.Add(this.lvDevices);
            this.tabDevices.Location = new System.Drawing.Point(4, 25);
            this.tabDevices.Name = "tabDevices";
            this.tabDevices.Padding = new System.Windows.Forms.Padding(15);
            this.tabDevices.Size = new System.Drawing.Size(642, 391);
            this.tabDevices.TabIndex = 1;
            this.tabDevices.Text = "Paired Devices";
            this.tabDevices.UseVisualStyleBackColor = true;
            // 
            // btnManualConnect
            // 
            this.btnManualConnect.Location = new System.Drawing.Point(435, 338);
            this.btnManualConnect.Name = "btnManualConnect";
            this.btnManualConnect.Size = new System.Drawing.Size(85, 27);
            this.btnManualConnect.TabIndex = 6;
            this.btnManualConnect.Text = "Connect";
            this.btnManualConnect.UseVisualStyleBackColor = true;
            this.btnManualConnect.Click += new System.EventHandler(this.btnManualConnect_Click);
            // 
            // txtManualPort
            // 
            this.txtManualPort.Location = new System.Drawing.Point(345, 340);
            this.txtManualPort.Name = "txtManualPort";
            this.txtManualPort.Size = new System.Drawing.Size(80, 24);
            this.txtManualPort.TabIndex = 5;
            this.txtManualPort.Text = "17160";
            // 
            // txtManualHost
            // 
            this.txtManualHost.Location = new System.Drawing.Point(145, 340);
            this.txtManualHost.Name = "txtManualHost";
            this.txtManualHost.PlaceholderText = "192.168.1.xxx";
            this.txtManualHost.Size = new System.Drawing.Size(190, 24);
            this.txtManualHost.TabIndex = 4;
            // 
            // lblManualConnect
            // 
            this.lblManualConnect.AutoSize = true;
            this.lblManualConnect.Location = new System.Drawing.Point(20, 343);
            this.lblManualConnect.Name = "lblManualConnect";
            this.lblManualConnect.Size = new System.Drawing.Size(117, 17);
            this.lblManualConnect.TabIndex = 3;
            this.lblManualConnect.Text = "Connect by IP/Port:";
            // 
            // btnPing
            // 
            this.btnPing.Location = new System.Drawing.Point(140, 290);
            this.btnPing.Name = "btnPing";
            this.btnPing.Size = new System.Drawing.Size(110, 30);
            this.btnPing.TabIndex = 2;
            this.btnPing.Text = "Test Ping";
            this.btnPing.UseVisualStyleBackColor = true;
            this.btnPing.Click += new System.EventHandler(this.btnPing_Click);
            // 
            // btnUnpair
            // 
            this.btnUnpair.Location = new System.Drawing.Point(20, 290);
            this.btnUnpair.Name = "btnUnpair";
            this.btnUnpair.Size = new System.Drawing.Size(110, 30);
            this.btnUnpair.TabIndex = 1;
            this.btnUnpair.Text = "Unpair Device";
            this.btnUnpair.UseVisualStyleBackColor = true;
            this.btnUnpair.Click += new System.EventHandler(this.btnUnpair_Click);
            // 
            // lvDevices
            // 
            this.lvDevices.FullRowSelect = true;
            this.lvDevices.GridLines = true;
            this.lvDevices.Location = new System.Drawing.Point(20, 20);
            this.lvDevices.MultiSelect = false;
            this.lvDevices.Name = "lvDevices";
            this.lvDevices.Size = new System.Drawing.Size(600, 260);
            this.lvDevices.TabIndex = 0;
            this.lvDevices.UseCompatibleStateImageBehavior = false;
            this.lvDevices.View = System.Windows.Forms.View.Details;
            // 
            // tabPlugins
            // 
            this.tabPlugins.Controls.Add(this.btnSavePlugins);
            this.tabPlugins.Controls.Add(this.clbPlugins);
            this.tabPlugins.Location = new System.Drawing.Point(4, 25);
            this.tabPlugins.Name = "tabPlugins";
            this.tabPlugins.Padding = new System.Windows.Forms.Padding(15);
            this.tabPlugins.Size = new System.Drawing.Size(642, 391);
            this.tabPlugins.TabIndex = 2;
            this.tabPlugins.Text = "Plugins";
            this.tabPlugins.UseVisualStyleBackColor = true;
            // 
            // btnSavePlugins
            // 
            this.btnSavePlugins.Location = new System.Drawing.Point(20, 335);
            this.btnSavePlugins.Name = "btnSavePlugins";
            this.btnSavePlugins.Size = new System.Drawing.Size(130, 32);
            this.btnSavePlugins.TabIndex = 1;
            this.btnSavePlugins.Text = "Save Plugin States";
            this.btnSavePlugins.UseVisualStyleBackColor = true;
            this.btnSavePlugins.Click += new System.EventHandler(this.btnSavePlugins_Click);
            // 
            // clbPlugins
            // 
            this.clbPlugins.CheckOnClick = true;
            this.clbPlugins.FormattingEnabled = true;
            this.clbPlugins.Location = new System.Drawing.Point(20, 20);
            this.clbPlugins.Name = "clbPlugins";
            this.clbPlugins.Size = new System.Drawing.Size(600, 300);
            this.clbPlugins.TabIndex = 0;
            // 
            // tabSharedFolders
            // 
            this.tabSharedFolders.Controls.Add(this.btnRemoveFolder);
            this.tabSharedFolders.Controls.Add(this.btnAddFolder);
            this.tabSharedFolders.Controls.Add(this.lbSharedFolders);
            this.tabSharedFolders.Location = new System.Drawing.Point(4, 25);
            this.tabSharedFolders.Name = "tabSharedFolders";
            this.tabSharedFolders.Padding = new System.Windows.Forms.Padding(15);
            this.tabSharedFolders.Size = new System.Drawing.Size(642, 391);
            this.tabSharedFolders.TabIndex = 3;
            this.tabSharedFolders.Text = "Shared Folders";
            this.tabSharedFolders.UseVisualStyleBackColor = true;
            // 
            // btnRemoveFolder
            // 
            this.btnRemoveFolder.Location = new System.Drawing.Point(145, 315);
            this.btnRemoveFolder.Name = "btnRemoveFolder";
            this.btnRemoveFolder.Size = new System.Drawing.Size(115, 32);
            this.btnRemoveFolder.TabIndex = 2;
            this.btnRemoveFolder.Text = "Remove Folder";
            this.btnRemoveFolder.UseVisualStyleBackColor = true;
            this.btnRemoveFolder.Click += new System.EventHandler(this.btnRemoveFolder_Click);
            // 
            // btnAddFolder
            // 
            this.btnAddFolder.Location = new System.Drawing.Point(20, 315);
            this.btnAddFolder.Name = "btnAddFolder";
            this.btnAddFolder.Size = new System.Drawing.Size(115, 32);
            this.btnAddFolder.TabIndex = 1;
            this.btnAddFolder.Text = "Add Folder...";
            this.btnAddFolder.UseVisualStyleBackColor = true;
            this.btnAddFolder.Click += new System.EventHandler(this.btnAddFolder_Click);
            // 
            // lbSharedFolders
            // 
            this.lbSharedFolders.FormattingEnabled = true;
            this.lbSharedFolders.ItemHeight = 17;
            this.lbSharedFolders.Location = new System.Drawing.Point(20, 20);
            this.lbSharedFolders.Name = "lbSharedFolders";
            this.lbSharedFolders.Size = new System.Drawing.Size(600, 276);
            this.lbSharedFolders.TabIndex = 0;
            // 
            // tabCommands
            // 
            this.tabCommands.Controls.Add(this.btnDeleteCommand);
            this.tabCommands.Controls.Add(this.btnAddCommand);
            this.tabCommands.Controls.Add(this.lvCommands);
            this.tabCommands.Location = new System.Drawing.Point(4, 25);
            this.tabCommands.Name = "tabCommands";
            this.tabCommands.Padding = new System.Windows.Forms.Padding(15);
            this.tabCommands.Size = new System.Drawing.Size(642, 391);
            this.tabCommands.TabIndex = 4;
            this.tabCommands.Text = "Run Commands";
            this.tabCommands.UseVisualStyleBackColor = true;
            // 
            // btnDeleteCommand
            // 
            this.btnDeleteCommand.Location = new System.Drawing.Point(155, 315);
            this.btnDeleteCommand.Name = "btnDeleteCommand";
            this.btnDeleteCommand.Size = new System.Drawing.Size(125, 32);
            this.btnDeleteCommand.TabIndex = 2;
            this.btnDeleteCommand.Text = "Delete Command";
            this.btnDeleteCommand.UseVisualStyleBackColor = true;
            this.btnDeleteCommand.Click += new System.EventHandler(this.btnDeleteCommand_Click);
            // 
            // btnAddCommand
            // 
            this.btnAddCommand.Location = new System.Drawing.Point(20, 315);
            this.btnAddCommand.Name = "btnAddCommand";
            this.btnAddCommand.Size = new System.Drawing.Size(125, 32);
            this.btnAddCommand.TabIndex = 1;
            this.btnAddCommand.Text = "Add Command...";
            this.btnAddCommand.UseVisualStyleBackColor = true;
            this.btnAddCommand.Click += new System.EventHandler(this.btnAddCommand_Click);
            // 
            // lvCommands
            // 
            this.lvCommands.FullRowSelect = true;
            this.lvCommands.GridLines = true;
            this.lvCommands.Location = new System.Drawing.Point(20, 20);
            this.lvCommands.MultiSelect = false;
            this.lvCommands.Name = "lvCommands";
            this.lvCommands.Size = new System.Drawing.Size(600, 280);
            this.lvCommands.TabIndex = 0;
            this.lvCommands.UseCompatibleStateImageBehavior = false;
            this.lvCommands.View = System.Windows.Forms.View.Details;
            // 
            // tabLogs
            // 
            this.tabLogs.Controls.Add(this.btnClearLogs);
            this.tabLogs.Controls.Add(this.btnRefreshLogs);
            this.tabLogs.Controls.Add(this.txtLogs);
            this.tabLogs.Location = new System.Drawing.Point(4, 25);
            this.tabLogs.Name = "tabLogs";
            this.tabLogs.Padding = new System.Windows.Forms.Padding(15);
            this.tabLogs.Size = new System.Drawing.Size(642, 391);
            this.tabLogs.TabIndex = 5;
            this.tabLogs.Text = "Diagnostics Log";
            this.tabLogs.UseVisualStyleBackColor = true;
            // 
            // btnClearLogs
            // 
            this.btnClearLogs.Location = new System.Drawing.Point(140, 325);
            this.btnClearLogs.Name = "btnClearLogs";
            this.btnClearLogs.Size = new System.Drawing.Size(100, 30);
            this.btnClearLogs.TabIndex = 2;
            this.btnClearLogs.Text = "Clear";
            this.btnClearLogs.UseVisualStyleBackColor = true;
            this.btnClearLogs.Click += new System.EventHandler(this.btnClearLogs_Click);
            // 
            // btnRefreshLogs
            // 
            this.btnRefreshLogs.Location = new System.Drawing.Point(20, 325);
            this.btnRefreshLogs.Name = "btnRefreshLogs";
            this.btnRefreshLogs.Size = new System.Drawing.Size(100, 30);
            this.btnRefreshLogs.TabIndex = 1;
            this.btnRefreshLogs.Text = "Refresh";
            this.btnRefreshLogs.UseVisualStyleBackColor = true;
            this.btnRefreshLogs.Click += new System.EventHandler(this.btnRefreshLogs_Click);
            // 
            // txtLogs
            // 
            this.txtLogs.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(250)))), ((int)(((byte)(250)))), ((int)(((byte)(250)))));
            this.txtLogs.Font = new System.Drawing.Font("Consolas", 8.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.txtLogs.Location = new System.Drawing.Point(20, 20);
            this.txtLogs.Multiline = true;
            this.txtLogs.Name = "txtLogs";
            this.txtLogs.ReadOnly = true;
            this.txtLogs.ScrollBars = System.Windows.Forms.ScrollBars.Both;
            this.txtLogs.Size = new System.Drawing.Size(600, 290);
            this.txtLogs.TabIndex = 0;
            // 
            // tabFirewall
            // 
            this.tabFirewall.Controls.Add(this.txtFirewallCommands);
            this.tabFirewall.Controls.Add(this.btnAddFirewallRules);
            this.tabFirewall.Controls.Add(this.lblFirewallStatus);
            this.tabFirewall.Location = new System.Drawing.Point(4, 25);
            this.tabFirewall.Name = "tabFirewall";
            this.tabFirewall.Padding = new System.Windows.Forms.Padding(15);
            this.tabFirewall.Size = new System.Drawing.Size(642, 391);
            this.tabFirewall.TabIndex = 6;
            this.tabFirewall.Text = "Firewall";
            this.tabFirewall.UseVisualStyleBackColor = true;
            // 
            // txtFirewallCommands
            // 
            this.txtFirewallCommands.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(250)))), ((int)(((byte)(250)))), ((int)(((byte)(250)))));
            this.txtFirewallCommands.Font = new System.Drawing.Font("Consolas", 8.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.txtFirewallCommands.Location = new System.Drawing.Point(20, 115);
            this.txtFirewallCommands.Multiline = true;
            this.txtFirewallCommands.Name = "txtFirewallCommands";
            this.txtFirewallCommands.ReadOnly = true;
            this.txtFirewallCommands.Size = new System.Drawing.Size(600, 150);
            this.txtFirewallCommands.TabIndex = 2;
            // 
            // btnAddFirewallRules
            // 
            this.btnAddFirewallRules.Location = new System.Drawing.Point(20, 65);
            this.btnAddFirewallRules.Name = "btnAddFirewallRules";
            this.btnAddFirewallRules.Size = new System.Drawing.Size(250, 35);
            this.btnAddFirewallRules.TabIndex = 1;
            this.btnAddFirewallRules.Text = "Add Firewall Rules (Elevated)";
            this.btnAddFirewallRules.UseVisualStyleBackColor = true;
            this.btnAddFirewallRules.Click += new System.EventHandler(this.btnAddFirewallRules_Click);
            // 
            // lblFirewallStatus
            // 
            this.lblFirewallStatus.AutoSize = true;
            this.lblFirewallStatus.Font = new System.Drawing.Font("Segoe UI", 10F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            this.lblFirewallStatus.Location = new System.Drawing.Point(20, 25);
            this.lblFirewallStatus.Name = "lblFirewallStatus";
            this.lblFirewallStatus.Size = new System.Drawing.Size(183, 19);
            this.lblFirewallStatus.TabIndex = 0;
            this.lblFirewallStatus.Text = "Firewall Status: Checking...";
            // 
            // SettingsForm
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.Color.White;
            this.ClientSize = new System.Drawing.Size(650, 420);
            this.Controls.Add(this.tabControl);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.Name = "SettingsForm";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "LinkDeck Settings";
            this.tabControl.ResumeLayout(false);
            this.tabGeneral.ResumeLayout(false);
            this.tabGeneral.PerformLayout();
            this.tabDevices.ResumeLayout(false);
            this.tabDevices.PerformLayout();
            this.tabPlugins.ResumeLayout(false);
            this.tabSharedFolders.ResumeLayout(false);
            this.tabCommands.ResumeLayout(false);
            this.tabLogs.ResumeLayout(false);
            this.tabLogs.PerformLayout();
            this.tabFirewall.ResumeLayout(false);
            this.tabFirewall.PerformLayout();
            this.ResumeLayout(false);
        }
    }
}
