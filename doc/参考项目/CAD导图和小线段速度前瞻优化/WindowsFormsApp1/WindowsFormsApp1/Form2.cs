using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using cszmcaux;

namespace WindowsFormsApp1
{
    public partial class 连接控制器 : Form
    {
        public static string Adrr;
        //定义全局变量（引用）
        private GlobalFn m_GloFn = GlobalFn.GetInstance();
        public 连接控制器()
        {
            InitializeComponent();
            if (m_GloFn.m_ZmotionCard.g_handle == (IntPtr)0)
            {
                this.Text = "未连接";
            }
            else
            {
                this.Text = Adrr + "控制器已连接";
            }
        }

        private void btn_Connet_Click(object sender, EventArgs e)
        {
            string adrr = C_IpAddress.Text;
            int iret = 0;
            if (m_GloFn.m_ZmotionCard.g_handle != (IntPtr)0)
            {
                iret = zmcaux.ZAux_Close(m_GloFn.m_ZmotionCard.g_handle); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Close", iret);
                m_GloFn.m_ZmotionCard.g_handle = (IntPtr)0;
            }
            //iret = zmcaux.ZAux_OpenEth(adrr, out m_GloFn.m_ZmotionCard.g_handle);
            //if (m_GloFn.m_ZmotionCard.g_handle != (IntPtr)0)
            if(m_GloFn.m_ZmotionCard.ZmcCardIni(adrr) && m_GloFn.m_ZCad.ZCadIni(adrr))
            {
                Adrr = adrr;
                this.Text = Adrr + "控制器已连接";
                this.Close();
            }
            else
            {
                this.Text = "未连接";
                MessageBox.Show("连接失败");
            }
        }

        private void IPADDRESS_DropDown(object sender, EventArgs e)
        {
            int i, num;
            string[] sArray;
            StringBuilder buffer = new StringBuilder(10240);
            string buff = new string('0', 10240);
            zmcaux.ZAux_SearchEthlist(buffer, 10230, 200);
            buff = "" + buffer;
            sArray = buff.Split(' ');
            num = buff.Split(' ').Length;

            C_IpAddress.Items.Clear();

            C_IpAddress.Items.Insert(0, "192.168.0.11");
            C_IpAddress.Items.Insert(0, "127.0.0.1");
            for (i = 0; i < num - 1; i++)
            {
                C_IpAddress.Items.Insert(i + 1, sArray[i].ToString());
            }
        }
    }

}
