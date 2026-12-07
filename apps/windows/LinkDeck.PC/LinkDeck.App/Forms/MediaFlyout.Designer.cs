namespace LinkDeck.App.Forms
{
    partial class MediaFlyout
    {
        private System.ComponentModel.IContainer components = null;
        private System.Windows.Forms.PictureBox picAlbumArt;
        private System.Windows.Forms.Label lblTitle;
        private System.Windows.Forms.Label lblArtist;
        private System.Windows.Forms.Label lblAlbum;
        private System.Windows.Forms.TrackBar trackBarSeek;
        private System.Windows.Forms.Label lblPosition;
        private System.Windows.Forms.Label lblDuration;
        private System.Windows.Forms.Button btnPrev;
        private System.Windows.Forms.Button btnPlayPause;
        private System.Windows.Forms.Button btnNext;
        private System.Windows.Forms.Button btnStop;
        private System.Windows.Forms.Label lblVolume;
        private System.Windows.Forms.TrackBar trackBarVolume;
        private System.Windows.Forms.Button btnRingerNormal;
        private System.Windows.Forms.Button btnRingerVibrate;
        private System.Windows.Forms.Button btnRingerSilent;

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
            this.picAlbumArt = new System.Windows.Forms.PictureBox();
            this.lblTitle = new System.Windows.Forms.Label();
            this.lblArtist = new System.Windows.Forms.Label();
            this.lblAlbum = new System.Windows.Forms.Label();
            this.trackBarSeek = new System.Windows.Forms.TrackBar();
            this.lblPosition = new System.Windows.Forms.Label();
            this.lblDuration = new System.Windows.Forms.Label();
            this.btnPrev = new System.Windows.Forms.Button();
            this.btnPlayPause = new System.Windows.Forms.Button();
            this.btnNext = new System.Windows.Forms.Button();
            this.btnStop = new System.Windows.Forms.Button();
            this.lblVolume = new System.Windows.Forms.Label();
            this.trackBarVolume = new System.Windows.Forms.TrackBar();
            this.btnRingerNormal = new System.Windows.Forms.Button();
            this.btnRingerVibrate = new System.Windows.Forms.Button();
            this.btnRingerSilent = new System.Windows.Forms.Button();
            ((System.ComponentModel.ISupportInitialize)(this.picAlbumArt)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.trackBarSeek)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.trackBarVolume)).BeginInit();
            this.SuspendLayout();
            // 
            // picAlbumArt
            // 
            this.picAlbumArt.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(230)))), ((int)(((byte)(230)))), ((int)(((byte)(230)))));
            this.picAlbumArt.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.picAlbumArt.Location = new System.Drawing.Point(15, 15);
            this.picAlbumArt.Name = "picAlbumArt";
            this.picAlbumArt.Size = new System.Drawing.Size(90, 90);
            this.picAlbumArt.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.picAlbumArt.TabIndex = 0;
            this.picAlbumArt.TabStop = false;
            // 
            // lblTitle
            // 
            this.lblTitle.Font = new System.Drawing.Font("Segoe UI", 10.5F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            this.lblTitle.Location = new System.Drawing.Point(115, 15);
            this.lblTitle.Name = "lblTitle";
            this.lblTitle.Size = new System.Drawing.Size(235, 22);
            this.lblTitle.TabIndex = 1;
            this.lblTitle.Text = "No Media Playing";
            // 
            // lblArtist
            // 
            this.lblArtist.Font = new System.Drawing.Font("Segoe UI", 9F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.lblArtist.ForeColor = System.Drawing.Color.DimGray;
            this.lblArtist.Location = new System.Drawing.Point(115, 40);
            this.lblArtist.Name = "lblArtist";
            this.lblArtist.Size = new System.Drawing.Size(235, 20);
            this.lblArtist.TabIndex = 2;
            this.lblArtist.Text = "Artist";
            // 
            // lblAlbum
            // 
            this.lblAlbum.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.lblAlbum.ForeColor = System.Drawing.Color.Gray;
            this.lblAlbum.Location = new System.Drawing.Point(115, 62);
            this.lblAlbum.Name = "lblAlbum";
            this.lblAlbum.Size = new System.Drawing.Size(235, 18);
            this.lblAlbum.TabIndex = 3;
            this.lblAlbum.Text = "Album";
            // 
            // trackBarSeek
            // 
            this.trackBarSeek.AutoSize = false;
            this.trackBarSeek.Location = new System.Drawing.Point(15, 115);
            this.trackBarSeek.Maximum = 100;
            this.trackBarSeek.Name = "trackBarSeek";
            this.trackBarSeek.Size = new System.Drawing.Size(335, 25);
            this.trackBarSeek.TabIndex = 4;
            this.trackBarSeek.TickStyle = System.Windows.Forms.TickStyle.None;
            this.trackBarSeek.Scroll += new System.EventHandler(this.trackBarSeek_Scroll);
            // 
            // lblPosition
            // 
            this.lblPosition.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.lblPosition.ForeColor = System.Drawing.Color.Gray;
            this.lblPosition.Location = new System.Drawing.Point(15, 140);
            this.lblPosition.Name = "lblPosition";
            this.lblPosition.Size = new System.Drawing.Size(60, 15);
            this.lblPosition.TabIndex = 5;
            this.lblPosition.Text = "0:00";
            // 
            // lblDuration
            // 
            this.lblDuration.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.lblDuration.ForeColor = System.Drawing.Color.Gray;
            this.lblDuration.Location = new System.Drawing.Point(290, 140);
            this.lblDuration.Name = "lblDuration";
            this.lblDuration.Size = new System.Drawing.Size(60, 15);
            this.lblDuration.TabIndex = 6;
            this.lblDuration.Text = "0:00";
            this.lblDuration.TextAlign = System.Drawing.ContentAlignment.TopRight;
            // 
            // btnPrev
            // 
            this.btnPrev.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnPrev.Font = new System.Drawing.Font("Segoe UI", 10F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            this.btnPrev.Location = new System.Drawing.Point(50, 160);
            this.btnPrev.Name = "btnPrev";
            this.btnPrev.Size = new System.Drawing.Size(55, 35);
            this.btnPrev.TabIndex = 7;
            this.btnPrev.Text = "⏮";
            this.btnPrev.UseVisualStyleBackColor = true;
            this.btnPrev.Click += new System.EventHandler(this.btnPrev_Click);
            // 
            // btnPlayPause
            // 
            this.btnPlayPause.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnPlayPause.Font = new System.Drawing.Font("Segoe UI", 12F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            this.btnPlayPause.Location = new System.Drawing.Point(115, 160);
            this.btnPlayPause.Name = "btnPlayPause";
            this.btnPlayPause.Size = new System.Drawing.Size(65, 35);
            this.btnPlayPause.TabIndex = 8;
            this.btnPlayPause.Text = "▶";
            this.btnPlayPause.UseVisualStyleBackColor = true;
            this.btnPlayPause.Click += new System.EventHandler(this.btnPlayPause_Click);
            // 
            // btnNext
            // 
            this.btnNext.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnNext.Font = new System.Drawing.Font("Segoe UI", 10F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            this.btnNext.Location = new System.Drawing.Point(190, 160);
            this.btnNext.Name = "btnNext";
            this.btnNext.Size = new System.Drawing.Size(55, 35);
            this.btnNext.TabIndex = 9;
            this.btnNext.Text = "⏭";
            this.btnNext.UseVisualStyleBackColor = true;
            this.btnNext.Click += new System.EventHandler(this.btnNext_Click);
            // 
            // btnStop
            // 
            this.btnStop.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnStop.Font = new System.Drawing.Font("Segoe UI", 9F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.btnStop.Location = new System.Drawing.Point(255, 160);
            this.btnStop.Name = "btnStop";
            this.btnStop.Size = new System.Drawing.Size(55, 35);
            this.btnStop.TabIndex = 10;
            this.btnStop.Text = "⏹";
            this.btnStop.UseVisualStyleBackColor = true;
            this.btnStop.Click += new System.EventHandler(this.btnStop_Click);
            // 
            // lblVolume
            // 
            this.lblVolume.Font = new System.Drawing.Font("Segoe UI", 8.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.lblVolume.Location = new System.Drawing.Point(15, 210);
            this.lblVolume.Name = "lblVolume";
            this.lblVolume.Size = new System.Drawing.Size(90, 20);
            this.lblVolume.TabIndex = 11;
            this.lblVolume.Text = "Phone Volume:";
            // 
            // trackBarVolume
            // 
            this.trackBarVolume.AutoSize = false;
            this.trackBarVolume.Location = new System.Drawing.Point(105, 205);
            this.trackBarVolume.Maximum = 100;
            this.trackBarVolume.Name = "trackBarVolume";
            this.trackBarVolume.Size = new System.Drawing.Size(245, 25);
            this.trackBarVolume.TabIndex = 12;
            this.trackBarVolume.TickStyle = System.Windows.Forms.TickStyle.None;
            this.trackBarVolume.Scroll += new System.EventHandler(this.trackBarVolume_Scroll);
            // 
            // btnRingerNormal
            // 
            this.btnRingerNormal.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnRingerNormal.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.btnRingerNormal.Location = new System.Drawing.Point(15, 245);
            this.btnRingerNormal.Name = "btnRingerNormal";
            this.btnRingerNormal.Size = new System.Drawing.Size(100, 28);
            this.btnRingerNormal.TabIndex = 13;
            this.btnRingerNormal.Text = "Normal";
            this.btnRingerNormal.UseVisualStyleBackColor = true;
            this.btnRingerNormal.Click += new System.EventHandler(this.btnRingerNormal_Click);
            // 
            // btnRingerVibrate
            // 
            this.btnRingerVibrate.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnRingerVibrate.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.btnRingerVibrate.Location = new System.Drawing.Point(130, 245);
            this.btnRingerVibrate.Name = "btnRingerVibrate";
            this.btnRingerVibrate.Size = new System.Drawing.Size(100, 28);
            this.btnRingerVibrate.TabIndex = 14;
            this.btnRingerVibrate.Text = "Vibrate";
            this.btnRingerVibrate.UseVisualStyleBackColor = true;
            this.btnRingerVibrate.Click += new System.EventHandler(this.btnRingerVibrate_Click);
            // 
            // btnRingerSilent
            // 
            this.btnRingerSilent.FlatStyle = System.Windows.Forms.FlatStyle.System;
            this.btnRingerSilent.Font = new System.Drawing.Font("Segoe UI", 8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.btnRingerSilent.Location = new System.Drawing.Point(245, 245);
            this.btnRingerSilent.Name = "btnRingerSilent";
            this.btnRingerSilent.Size = new System.Drawing.Size(100, 28);
            this.btnRingerSilent.TabIndex = 15;
            this.btnRingerSilent.Text = "Silent";
            this.btnRingerSilent.UseVisualStyleBackColor = true;
            this.btnRingerSilent.Click += new System.EventHandler(this.btnRingerSilent_Click);
            // 
            // MediaFlyout
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.Color.White;
            this.ClientSize = new System.Drawing.Size(365, 290);
            this.Controls.Add(this.btnRingerSilent);
            this.Controls.Add(this.btnRingerVibrate);
            this.Controls.Add(this.btnRingerNormal);
            this.Controls.Add(this.trackBarVolume);
            this.Controls.Add(this.lblVolume);
            this.Controls.Add(this.btnStop);
            this.Controls.Add(this.btnNext);
            this.Controls.Add(this.btnPlayPause);
            this.Controls.Add(this.btnPrev);
            this.Controls.Add(this.lblDuration);
            this.Controls.Add(this.lblPosition);
            this.Controls.Add(this.trackBarSeek);
            this.Controls.Add(this.lblAlbum);
            this.Controls.Add(this.lblArtist);
            this.Controls.Add(this.lblTitle);
            this.Controls.Add(this.picAlbumArt);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedToolWindow;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "MediaFlyout";
            this.ShowInTaskbar = false;
            this.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            this.Text = "Phone Media Controller";
            this.TopMost = true;
            ((System.ComponentModel.ISupportInitialize)(this.picAlbumArt)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.trackBarSeek)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.trackBarVolume)).EndInit();
            this.ResumeLayout(false);
        }
    }
}
