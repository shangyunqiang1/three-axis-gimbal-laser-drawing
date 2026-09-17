namespace WindowsFormsApp1
{
    partial class 连接控制器
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.groupBox1 = new System.Windows.Forms.GroupBox();
            this.btn_Connet = new System.Windows.Forms.Button();
            this.C_IpAddress = new System.Windows.Forms.ComboBox();
            this.label2 = new System.Windows.Forms.Label();
            this.groupBox1.SuspendLayout();
            this.SuspendLayout();
            // 
            // groupBox1
            // 
            this.groupBox1.Controls.Add(this.btn_Connet);
            this.groupBox1.Controls.Add(this.C_IpAddress);
            this.groupBox1.Controls.Add(this.label2);
            this.groupBox1.Location = new System.Drawing.Point(12, 12);
            this.groupBox1.Name = "groupBox1";
            this.groupBox1.Size = new System.Drawing.Size(276, 55);
            this.groupBox1.TabIndex = 22;
            this.groupBox1.TabStop = false;
            this.groupBox1.Text = "控制器链接";
            // 
            // btn_Connet
            // 
            this.btn_Connet.Location = new System.Drawing.Point(185, 20);
            this.btn_Connet.Name = "btn_Connet";
            this.btn_Connet.Size = new System.Drawing.Size(63, 20);
            this.btn_Connet.TabIndex = 17;
            this.btn_Connet.Text = "连接";
            this.btn_Connet.UseVisualStyleBackColor = true;
            this.btn_Connet.Click += new System.EventHandler(this.btn_Connet_Click);
            // 
            // C_IpAddress
            // 
            this.C_IpAddress.FormattingEnabled = true;
            this.C_IpAddress.Location = new System.Drawing.Point(57, 20);
            this.C_IpAddress.Name = "C_IpAddress";
            this.C_IpAddress.Size = new System.Drawing.Size(114, 20);
            this.C_IpAddress.TabIndex = 16;
            this.C_IpAddress.Text = "192.168.0.11";
            this.C_IpAddress.DropDown += new System.EventHandler(this.IPADDRESS_DropDown);
            // 
            // label2
            // 
            this.label2.AutoSize = true;
            this.label2.Location = new System.Drawing.Point(22, 24);
            this.label2.Name = "label2";
            this.label2.Size = new System.Drawing.Size(23, 12);
            this.label2.TabIndex = 15;
            this.label2.Text = "IP:";
            // 
            // 连接控制器
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(309, 86);
            this.Controls.Add(this.groupBox1);
            this.Name = "连接控制器";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "未连接";
            this.groupBox1.ResumeLayout(false);
            this.groupBox1.PerformLayout();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.GroupBox groupBox1;
        private System.Windows.Forms.Button btn_Connet;
        private System.Windows.Forms.ComboBox C_IpAddress;
        private System.Windows.Forms.Label label2;
    }
}