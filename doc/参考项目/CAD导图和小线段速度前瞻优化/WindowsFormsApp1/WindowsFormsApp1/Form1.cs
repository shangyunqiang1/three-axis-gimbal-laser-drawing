using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using cszmcaux;
using ZmotionCadDll;
using static System.Windows.Forms.AxHost;
using static System.Windows.Forms.VisualStyles.VisualStyleElement;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.StartPanel;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.Window;
using static ZmotionCadDll.ZmotionCad;
using System.Diagnostics;

namespace WindowsFormsApp1
{
    public partial class 主界面 : Form
    {
        //定义全局变量（引用）
        private GlobalFn m_GloFn = GlobalFn.GetInstance();

        //鼠标响应绘图变量
        public bool isDrawing = false;
        public Point startPoint = Point.Empty;
        public Point currentPoint = Point.Empty;
        public Bitmap drawArea;
        public Graphics graphics;
        public DrawMode currentMode = DrawMode.Freehand;
        public Color currentColor = Color.Blue;
        public int penWidth = 2;
        //绘制多线段
        public bool isDrawingPolyline = false;
        public List<Point> polylinePoints = new List<Point>();
        public enum DrawMode
        {
            Freehand,
            Line,
            Polyline,
            Rectangle,
            Circle,
            Arc
        }

        //XYZU位置变量
        public float XCurDpos = 0;
        public float YCurDpos = 0;
        public float ZCurDpos = 0;
        public float UCurDpos = 0;

        //状态显示
        public string RunStatus = "待机";
        public string RunTime = "";
        public string RunSpeed = "";
        //记录时间
        public DateTime WorkStart = DateTime.Now;

        public Thread MoveThread;
        public Thread HomeThread;


        public 主界面()
        {
            InitializeComponent();
            控件检测.Start();
            读取位置.Start();
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            m_GloFn.m_ZCad.m_BitImage = new Bitmap(CadShow.Width, CadShow.Height);      //设置图像大小
            //PicBox和图象绑定
            m_GloFn.m_ZCad.g = Graphics.FromImage(m_GloFn.m_ZCad.m_BitImage);       
            CadShow.Image = m_GloFn.m_ZCad.m_BitImage;
            //设置像素格式
            m_GloFn.m_ZCad.g.SmoothingMode = SmoothingMode.AntiAlias;
            CadShow.MouseWheel += new MouseEventHandler(this.CadShow_MouseWheel);
            this.KeyPreview = true;
            RunStatus = "待机";
        }

        #region 定时器刷新状态检测
        private void 控件检测_Tick(object sender, EventArgs e)
        {
            //控制器没有初始化好不让按钮操作
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                连接CToolStripMenuItem.Enabled = false;
                断开连接DToolStripMenuItem.Enabled = true;
                控制器复位RToolStripMenuItem.Enabled = true;
                输入NToolStripMenuItem.Enabled = true;
                输出PToolStripMenuItem.Enabled = true;
                参数设置ToolStripMenuItem.Enabled = true;
                图形优化ToolStripMenuItem.Enabled = true;
                自动排序ToolStripMenuItem.Enabled = true;
                手动排序ToolStripMenuItem.Enabled = true;
                仅处理选中图形toolStripMenuItem.Enabled = true;
                图形显示ToolStripMenuItem.Enabled = true;
            }
            else
            {
                连接CToolStripMenuItem.Enabled = true;
                断开连接DToolStripMenuItem.Enabled = false;
                控制器复位RToolStripMenuItem.Enabled = false;
                输入NToolStripMenuItem.Enabled = false;
                输出PToolStripMenuItem.Enabled = false;
                参数设置ToolStripMenuItem.Enabled = false;
                图形优化ToolStripMenuItem.Enabled = false;
                自动排序ToolStripMenuItem.Enabled = false;
                手动排序ToolStripMenuItem.Enabled = false;
                仅处理选中图形toolStripMenuItem.Enabled = false;
                图形显示ToolStripMenuItem.Enabled = false;
            }
        }

        private void 读取位置_Tick(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                int iret = 0;
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle,m_GloFn.m_ZmotionCard.m_nAxis_X,ref XCurDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Y, ref YCurDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Z, ref ZCurDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, ref UCurDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);

                txt_XDpos.Text = XCurDpos.ToString();
                txt_YDpos.Text = YCurDpos.ToString();
                txt_ZDpos.Text = ZCurDpos.ToString();
                txt_UDpos.Text = UCurDpos.ToString();

                txt_ChooseNum.Text = m_GloFn.m_ZCad.m_nChooseVectNum.ToString();
                tb_RunStatus.Text = RunStatus;

                if (RunStatus == "自动运行中")
                {
                    float vpspeed = 0;
                    iret = zmcaux.ZAux_Direct_GetVpSpeed(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref vpspeed); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetVpSpeed", iret);
                    txt_RunSpeed.Text = vpspeed.ToString() + "mm/s";
                    TimeSpan diff = DateTime.Now - WorkStart;
                    tb_RunTime.Text = diff.TotalMilliseconds.ToString() + "ms";
                }
                else
                {
                    txt_RunSpeed.Text = "未运行";
                    tb_RunTime.Text = "未运行";
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    return;
                }
                CadShow.Invalidate();
            }
        }

        #endregion

        #region 控制器连接按钮响应
        private void 连接CToolStripMenuItem_Click(object sender, EventArgs e)
        {
            连接控制器 dialog = new 连接控制器();
            //dialog.MdiParent = this;
            dialog.Show();
        }

        private void 断开连接DToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.g_handle != (IntPtr)0)
            {
                int iret = 0;
                iret += zmcaux.ZAux_Close(m_GloFn.m_ZmotionCard.g_handle); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Close", iret);
                iret += zmcaux.ZAux_Close(m_GloFn.m_ZCad.g_handle); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Close", iret);
                m_GloFn.m_ZmotionCard.g_handle = (IntPtr)0;
                m_GloFn.m_ZCad.g_handle = (IntPtr)0;
                m_GloFn.m_ZmotionCard.m_bInited = false;
                m_GloFn.m_ZCad.m_bInited = false;
            }
        }

        private void 退出XToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }


        #endregion

        #region CAD处理按钮响应

        #region 导入CAD
        private void 打开ToolStripMenuItem_Click(object sender, EventArgs e)
        {

            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                OpenFileDialog openFileDialog1 = new OpenFileDialog();
                openFileDialog1.InitialDirectory = "\\";
                openFileDialog1.Filter = "DXF File(*.dxf)|*.dxf|PLT File(*.PLT)|*.PLT|AI File(*.AI)|*.AI|DST File(*.DST)|*.DST";
                openFileDialog1.RestoreDirectory = true;
                openFileDialog1.FilterIndex = 1;
                if (openFileDialog1.ShowDialog() == DialogResult.OK)            //打开配置文件
                {
                    string strFilePath = openFileDialog1.FileName;
                    //导入CAD文件
                    if (!m_GloFn.m_ZCad.ZcadReadFile(strFilePath))
                    {
                        MessageBox.Show("导入文件失败");
                        return;
                    }
                    //计算比例
                    if (!m_GloFn.m_ZCad.ZcadPicBoxMath(CadShow.Width, CadShow.Height))
                    {
                        MessageBox.Show("导入文件失败");
                        return;
                    }
                    //获取轨迹数组
                    if (!m_GloFn.m_ZCad.ZcadArrayGet())
                    {
                        MessageBox.Show("获取轨迹失败");
                        return;
                    }
                    //绘制一遍CAD
                    if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked,XCurDpos,YCurDpos, UCurDpos))
                    {
                        MessageBox.Show("绘制失败");
                        return;
                    }
                    this.Text = strFilePath + "-CadDemo";
                    //控件刷新显示
                    CadShow.Invalidate();
                }
            }
            else
            {
                MessageBox.Show("检测到尚未连接控制器,请先连接控制器再进行操作");
                return;
            }
        }
        #endregion

        #region CAD编辑
       
        private void 去除极小图形ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            int iret = ZmotionCad.ZMotionCadArray_DelLitSeg(Convert.ToDouble(去除图形尺寸X.Text), Convert.ToDouble(去除图形尺寸Y.Text), bChoose);   //小图范围5*5
            m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_DelLitSeg", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 去除重复线ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            int iret = ZmotionCad.ZMotionCadArray_DelSameSeg(bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_DelSameSeg", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 合并相连线ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            int iret = ZmotionCad.ZMotionCadArray_MergeSeg(Convert.ToDouble(可合并的最大距离.Text), bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_MergeSeg", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 曲线平滑ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            int iret = ZmotionCad.ZMotionCadArray_CurveSmooth(Convert.ToDouble(曲线参考精度.Text), bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_CurveSmooth", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 优化空移ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            int iret = ZmotionCad.ZMotionCadArray_OptimizeAbs(Convert.ToDouble(空移参考精度.Text), bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_OptimizeAbs", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        //删除按钮
        private void CadDel_Click(object sender, EventArgs e)
        {
            while (m_GloFn.m_ZCad.m_nChooseVectNum > 0)
            {
                int iret = ZmotionCad.ZMotionCadArray_GetVectNum(ref m_GloFn.m_ZCad.m_nZCad_ArrayLen);           //获取图形长度
                m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_GetVectNum", iret);
                m_GloFn.m_ZCad.m_ZCad_ArrayInfo = new ZmotionCad.Struct_ZCad_Array[m_GloFn.m_ZCad.m_nZCad_ArrayLen];

                iret = ZmotionCad.ZMotionCadArray_GetVectArray(ref m_GloFn.m_ZCad.m_ZCad_ArrayInfo[0], m_GloFn.m_ZCad.m_nZCad_ArrayLen);         //获取图形数据  
                m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_GetVectArray", iret);
                m_GloFn.m_ZCad.m_nChooseVectNum = 0;
                m_GloFn.m_ZCad.m_nCloseVectNum = 0;
                for (int i = 0; i < m_GloFn.m_ZCad.m_nZCad_ArrayLen; i++)                //遍历数组
                {
                    if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nInVectFrist == 1))     //是曲线起始
                    {
                        if (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nChoose == 1)                 //是否选中
                        {
                            m_GloFn.m_ZCad.m_nChooseVectNum++;
                        }
                        m_GloFn.m_ZCad.m_nCloseVectNum++;
                    }
                }
                int iclosenum = 0;
                for (int i = 0; i < m_GloFn.m_ZCad.m_nZCad_ArrayLen; i++)                //遍历数组
                {
                    if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nInVectFrist == 1))     //是曲线起始
                    {
                        if (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nChoose == 1)                 //是否选中
                        {
                           iret =  ZmotionCad.ZMotionCadArray_DelOne(iclosenum); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_DelOne", iret);
                           break;
                        }
                        iclosenum++;
                    }
                }
            }
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        //上移
        private void CadUp_Click(object sender, EventArgs e)
        {
            MoveEditCad(0, Convert.ToDouble(EditMoveSpeed.Text));
        }

        //下移
        private void CadDown_Click(object sender, EventArgs e)
        {
            MoveEditCad(0, -Convert.ToDouble(EditMoveSpeed.Text));
        }

        //左移
        private void CadLeft_Click(object sender, EventArgs e)
        {
            MoveEditCad(-Convert.ToDouble(EditMoveSpeed.Text), 0);
        }

        //右移
        private void CadRight_Click(object sender, EventArgs e)
        {
            MoveEditCad(Convert.ToDouble(EditMoveSpeed.Text), 0);
        }

        public void MoveEditCad(double x, double y)
        {
            int iclosenum = 0;
            int iclosechoose = 0;
            int iret = 0;
            for (int i = 0; i < m_GloFn.m_ZCad.m_nZCad_ArrayLen; i++)                //遍历数组
            {
                if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nInVectFrist == 1))     //是曲线起始
                {
                    if (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nChoose == 1)                 //是否选中
                    {
                        if (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nItemtype == ZCAD_ITEMTYPE_VECTLine)
                        {
                            iret = ZmotionCad.ZMotionCadArray_Move(x, y, iclosenum); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_Move", iret);
                        }
                        iclosechoose++;
                    }
                    iclosenum++;
                }
            }
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }
        #endregion

        #region 自动排序
        private void 网格排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_GridsSort(Convert.ToDouble(网格宽度.Text), Convert.ToDouble(网格长度.Text), bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_GridsSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 最小空移排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_MinAbsSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_MinAbsSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 小图优先排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_MinVectSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_MinVectSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 从内到外排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_InSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_InSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 从左到右排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_LeftSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_LeftSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 从右到左排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_RightSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_RightSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 从上到下排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_TopSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_TopSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 从下到上排序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool bChoose = 仅处理选中图形toolStripMenuItem.Checked;
            bool bReSort = 允许反向ToolStripMenuItem.Checked;
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_BottomSort(bReSort, bChoose); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_BottomSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }




        #endregion

        #region 手动排序
        private void 反序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_ReSort(); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_ReSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }
        private void 前移ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_HandSort(1); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_HandSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 后移ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_HandSort(2); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_HandSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 移到第一个ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_HandSort(3); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_HandSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos , UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }

        private void 移到最后一个ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int iret = 0;
            iret = ZmotionCad.ZMotionCadArray_HandSort(4); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_HandSort", iret);
            if (iret == 0)
            {
                //获取轨迹数组
                if (!m_GloFn.m_ZCad.ZcadArrayGet())
                {
                    MessageBox.Show("获取轨迹失败");
                    return;
                }

                //绘制一遍CAD
                if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
                {
                    MessageBox.Show("绘制失败");
                    return;
                }
                //控件刷新显示
                CadShow.Invalidate();
            }
        }
        #endregion

        #region 视图显示
        private void 空移ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (空移ToolStripMenuItem.Checked)
                空移ToolStripMenuItem.Checked = false;
            else
                空移ToolStripMenuItem.Checked = true;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();

        }

        private void 顺序ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (顺序ToolStripMenuItem.Checked)
                顺序ToolStripMenuItem.Checked = false;
            else
                顺序ToolStripMenuItem.Checked = true;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        private void 起点ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (起点ToolStripMenuItem.Checked)
                起点ToolStripMenuItem.Checked = false;
            else
                起点ToolStripMenuItem.Checked = true;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        private void 方向ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (方向ToolStripMenuItem.Checked)
                方向ToolStripMenuItem.Checked = false;
            else
                方向ToolStripMenuItem.Checked = true;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        private void 坐标系ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (坐标系ToolStripMenuItem.Checked)
                坐标系ToolStripMenuItem.Checked = false;
            else
                坐标系ToolStripMenuItem.Checked = true;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        #endregion

        #region 添加新图形
        //直线
        private void CadNewLine_Click(object sender, EventArgs e)
        {
            currentMode = DrawMode.Line;
        }

        //多线段
        private void CadNewMultLine_Click(object sender, EventArgs e)
        {
            currentMode = DrawMode.Polyline;
        }

        //矩形
        private void CadNewRect_Click(object sender, EventArgs e)
        {
            currentMode = DrawMode.Rectangle;
        }

        //圆弧
        private void CadNewArc_Click(object sender, EventArgs e)
        {
            currentMode = DrawMode.Arc;
        }

        //整圆
        private void CadNewCirc_Click(object sender, EventArgs e)
        {
            currentMode = DrawMode.Circle;
        }
        #endregion

        #endregion

        #region 鼠标响应事件

        private void CadShow_MouseWheel(object sender, MouseEventArgs e)
        {
            // 记录当前鼠标位置相对于图片的位置
            Point mousePos = e.Location;
            Point imagePos = new Point(
                (int)(mousePos.X / m_GloFn.m_ZCad.m_dZoomFactor),
                (int)(mousePos.Y / m_GloFn.m_ZCad.m_dZoomFactor)
            );

            double oldzoom;
            oldzoom = m_GloFn.m_ZCad.m_dZoomFactor;
            // 根据滚轮方向调整缩放因子
            if (e.Delta > 0)
            {
                m_GloFn.m_ZCad.m_dZoomFactor *= 1.1; // 放大
            }
            else
            {
                m_GloFn.m_ZCad.m_dZoomFactor /= 1.1; // 缩小
            }

            // 限制缩放范围
            if (m_GloFn.m_ZCad.m_dZoomFactor < 0.1) m_GloFn.m_ZCad.m_dZoomFactor = 0.1;
            if (m_GloFn.m_ZCad.m_dZoomFactor > 10) m_GloFn.m_ZCad.m_dZoomFactor = 10;
            //缩放带来的偏移变化
            m_GloFn.m_ZCad.m_dTranX = mousePos.X - (mousePos.X - m_GloFn.m_ZCad.m_dTranX) * m_GloFn.m_ZCad.m_dZoomFactor / oldzoom;
            m_GloFn.m_ZCad.m_dTranY = CadShow.Height - mousePos.Y - (CadShow.Height - mousePos.Y - m_GloFn.m_ZCad.m_dTranY) * m_GloFn.m_ZCad.m_dZoomFactor / oldzoom;
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        private void CadShow_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                startPoint = new Point(e.X, e.Y); // 调整坐标偏移
                currentPoint = startPoint;
                switch (currentMode)
                {
                    case DrawMode.Polyline:
                        if (!isDrawingPolyline)
                        {
                            // 开始绘制一条新的多线段
                            polylinePoints.Clear();
                            polylinePoints.Add(startPoint); // 添加第一个顶点
                            isDrawingPolyline = true;
                        }
                        else
                        {
                            //polylinePoints.Add(e.Location);
                        }
                        break;
                    default:
                        isDrawing = true;
                        break;
                }
            }
            else if (e.Button == MouseButtons.Right && currentMode ==DrawMode.Freehand) //移动
            {
                startPoint = new Point(e.X, e.Y); // 调整坐标偏移
            }
       
        }

        private void CadShow_MouseMove(object sender, MouseEventArgs e)
        {
            if ((isDrawing || isDrawingPolyline) && e.Button == MouseButtons.Left) 
            {
                currentPoint = new Point(e.X, e.Y);

                //switch (currentMode)
                //{
                //    case DrawMode.Freehand:
                //        //DrawFreehand();
                //        break;
                //    default:
                //        CadShow.Invalidate(); // 临时预览形状
                //        break;
                //}
                CadShow.Invalidate(); // 临时预览形状
            }
            if (e.Button == MouseButtons.Right && currentMode == DrawMode.Freehand)
            {
                currentPoint = new Point(e.X, e.Y);
            }
        }

        private void CadShow_MouseUp(object sender, MouseEventArgs e)
        {
            if (isDrawing)
            {
                isDrawing = false;
                currentPoint = new Point(e.X, e.Y);
                double dPrevXPos, dPrevYPos, dCurXPos, dCurYPos;
                dPrevXPos = (double)((startPoint.X - m_GloFn.m_ZCad.m_dTranX) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                dPrevYPos = (double)((CadShow.Height - startPoint.Y - m_GloFn.m_ZCad.m_dTranY) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                dCurXPos = (double)((currentPoint.X - m_GloFn.m_ZCad.m_dTranX) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                dCurYPos = (double)((CadShow.Height - currentPoint.Y - m_GloFn.m_ZCad.m_dTranY) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                int iret = 0;
                ZmotionCad.Struct_ZCad_Array[] ZcadNew;
                switch (currentMode)
                {
                    
                    //松开鼠标做对应动作
                    case DrawMode.Freehand: //框选
                        
                        if (startPoint.X > currentPoint.X)                             //左选
                        {
                            iret = ZmotionCad.ZMotionCadArray_SelRightToLeft(dPrevXPos, dPrevYPos, dCurXPos, dCurYPos, false); //m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_SelRightToLeft", iret);
                        }
                        else if (startPoint.X < currentPoint.X)                         //右选
                        {
                            iret = ZmotionCad.ZMotionCadArray_SelLeftToRight(dPrevXPos, dPrevYPos, dCurXPos, dCurYPos, false); //m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_SelLeftToRight", iret);

                        }
                        else
                        {
                            iret = ZmotionCad.ZMotionCadArray_SelOne(dPrevXPos, dPrevYPos, 5.0 / m_GloFn.m_ZCad.m_dUnitsPerMm, false); //m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_SelOne", iret);
                        }
                        break;
                    case DrawMode.Line: //添加直线
                        ZcadNew = new ZmotionCad.Struct_ZCad_Array[2];
                        //创建两点
                        ZcadNew[0] = new ZmotionCad.Struct_ZCad_Array
                        {
                            m_nItemtype = ZCAD_ITEMTYPE_VECTLine,
                            m_nInVectFrist = 1,
                            m_nEmptyMove = 1,
                            m_dGetStartX = dPrevXPos,
                            m_dGetStartY = dPrevYPos,
                            x1 = dPrevXPos,
                            y1 = dPrevYPos,
                            x2 = dPrevXPos,
                            y2 = dPrevYPos
                        };
                        ZcadNew[1] = new ZmotionCad.Struct_ZCad_Array
                        {
                            m_nItemtype = ZCAD_ITEMTYPE_VECTLine,
                            m_nInVectFrist = 0,
                            m_nEmptyMove = 0,
                            m_dGetStartX = dPrevXPos,
                            m_dGetStartY = dPrevYPos,
                            x1 = dPrevXPos,
                            y1 = dPrevYPos,
                            x2 = dCurXPos,
                            y2 = dCurYPos
                        };
                        iret = ZmotionCad.ZMotionCadArray_ItemInsert(ref ZcadNew[0], 2, m_GloFn.m_ZCad.m_nZCad_ArrayLen - 1); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_ItemInsert", iret);
                        break;
                    case DrawMode.Rectangle:
                        //添加矩形
                        ZcadNew = new ZmotionCad.Struct_ZCad_Array[5];   //矩形4个点
                        ZcadNew[0] = new ZmotionCad.Struct_ZCad_Array
                        {
                            m_nItemtype = ZCAD_ITEMTYPE_VECTLine,
                            m_nInVectFrist = 1,
                            m_nEmptyMove = 1,
                            m_dGetStartX = dPrevXPos,
                            m_dGetStartY = dPrevYPos,
                            x1 = dPrevXPos,
                            y1 = dPrevYPos,
                            x2 = dPrevXPos,
                            y2 = dPrevYPos
                        };
                        for (int i = 1; i < 5; i++)
                        {
                            ZcadNew[i] = ZcadNew[0];
                            ZcadNew[i].m_nInVectFrist = 0;
                            ZcadNew[i].m_nEmptyMove = 0;
                        }
                        ZcadNew[1].x1 = dPrevXPos;
                        ZcadNew[1].y1 = dPrevYPos;
                        ZcadNew[1].x2 = dPrevXPos;
                        ZcadNew[1].y2 = dCurYPos;
                        ZcadNew[2].x1 = dPrevXPos;
                        ZcadNew[2].y1 = dCurYPos;
                        ZcadNew[2].x2 = dCurXPos;
                        ZcadNew[2].y2 = dCurYPos;
                        ZcadNew[3].x1 = dCurXPos;
                        ZcadNew[3].y1 = dCurYPos;
                        ZcadNew[3].x2 = dCurXPos;
                        ZcadNew[3].y2 = dPrevYPos;
                        ZcadNew[4].x1 = dCurXPos;
                        ZcadNew[4].y1 = dPrevYPos;
                        ZcadNew[4].x2 = dPrevXPos;
                        ZcadNew[4].y2 = dPrevYPos;
                        iret = ZmotionCad.ZMotionCadArray_ItemInsert(ref ZcadNew[0], 5, m_GloFn.m_ZCad.m_nZCad_ArrayLen - 1); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_ItemInsert", iret);
                        break;
                    case DrawMode.Circle:
                        //DrawCircle();
                        break;
                    case DrawMode.Arc:
                        //DrawArc();
                        break;
                }

                currentMode = DrawMode.Freehand;
            }

            if(isDrawingPolyline ) 
            {
                if (e.Button == MouseButtons.Left)
                {
                    // 记录此时点位
                    polylinePoints.Add(e.Location);
                }

                if (e.Button == MouseButtons.Right)
                {
                    //取消绘制多线段
                    isDrawingPolyline = false;
                    ZmotionCad.Struct_ZCad_Array[] ZcadNew = new ZmotionCad.Struct_ZCad_Array[polylinePoints.Count()];
                    ZcadNew[0] = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[m_GloFn.m_ZCad.m_nZCad_ArrayLen - 1];
                    ZcadNew[0].m_nItemtype = ZCAD_ITEMTYPE_VECTLine;
                    ZcadNew[0].m_nInVectFrist = 1;
                    ZcadNew[0].m_nEmptyMove = 1;
                    ZcadNew[0].m_dGetStartX = (double)((polylinePoints[0].X - m_GloFn.m_ZCad.m_dTranX) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                    ZcadNew[0].m_dGetStartY = (double)((CadShow.Height - polylinePoints[0].Y - m_GloFn.m_ZCad.m_dTranY) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                    ZcadNew[0].x1 = ZcadNew[0].m_dGetStartX;
                    ZcadNew[0].y1 = ZcadNew[0].m_dGetStartY;
                    ZcadNew[0].x2 = ZcadNew[0].m_dGetStartX;
                    ZcadNew[0].y2 = ZcadNew[0].m_dGetStartY;
                    //ZmotionCad.ZMotionCadArray_NewOne(ZcadNew[0]);
                    for (int i = 1; i < polylinePoints.Count(); i++)
                    {
                        ZcadNew[i] = ZcadNew[0];
                        ZcadNew[i].m_nInVectFrist = 0;
                        ZcadNew[i].m_nEmptyMove = 0;
                        ZcadNew[i].x1 = (double)((polylinePoints[i - 1].X - m_GloFn.m_ZCad.m_dTranX) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                        ZcadNew[i].y1 = (double)((CadShow.Height - polylinePoints[i - 1].Y - m_GloFn.m_ZCad.m_dTranY) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                        ZcadNew[i].x2 = (double)((polylinePoints[i].X - m_GloFn.m_ZCad.m_dTranX) / m_GloFn.m_ZCad.m_dUnitsPerMm); ;
                        ZcadNew[i].y2 = (double)((CadShow.Height - polylinePoints[i].Y - m_GloFn.m_ZCad.m_dTranY) / m_GloFn.m_ZCad.m_dUnitsPerMm);
                    }
                    int iret = 0;
                    iret = ZmotionCad.ZMotionCadArray_ItemInsert(ref ZcadNew[0], polylinePoints.Count(), m_GloFn.m_ZCad.m_nZCad_ArrayLen - 1); m_GloFn.m_ZCad.CommandHandler("ZMotionCadArray_ItemInsert", iret);
                    polylinePoints.Clear();
                    currentMode = DrawMode.Freehand;
                }
            }

            if (e.Button == MouseButtons.Right && currentMode == DrawMode.Freehand)
            {
                //移动带来的偏移变化
                m_GloFn.m_ZCad.m_dTranX = currentPoint.X - (startPoint.X - m_GloFn.m_ZCad.m_dTranX);
                m_GloFn.m_ZCad.m_dTranY = CadShow.Height - currentPoint.Y - (CadShow.Height - startPoint.Y - m_GloFn.m_ZCad.m_dTranY);
            }
        
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        #endregion

        #region PicBox控件响应(配合鼠标响应)
        private void CadShow_ClientSizeChanged(object sender, EventArgs e)
        {
            //控件大小变化了
            int imagex, imagey;
            imagex = CadShow.Width;
            imagey = CadShow.Height;
            if (CadShow.Width < 1) imagex = 1;
            if (CadShow.Height < 1) imagey = 1;

            m_GloFn.m_ZCad.m_BitImage = new Bitmap(imagex, imagey);      //设置图像大小
            m_GloFn.m_ZCad.g = Graphics.FromImage(m_GloFn.m_ZCad.m_BitImage);
            CadShow.Image = m_GloFn.m_ZCad.m_BitImage;

            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //绘制一遍CAD
            if (!m_GloFn.m_ZCad.ZcadShowPic(CadShow.Width, CadShow.Height, 坐标系ToolStripMenuItem.Checked, 顺序ToolStripMenuItem.Checked, 空移ToolStripMenuItem.Checked, 起点ToolStripMenuItem.Checked, 方向ToolStripMenuItem.Checked, XCurDpos, YCurDpos, UCurDpos))
            {
                MessageBox.Show("绘制失败");
                return;
            }
            CadShow.Invalidate();
        }

        private void CadShow_Paint(object sender, PaintEventArgs e)
        {
            // 绘制临时预览形状
            if (isDrawing || isDrawingPolyline)
            {
                switch (currentMode)
                {
                    case DrawMode.Freehand:
                        int x = Math.Min(startPoint.X, currentPoint.X);
                        int y = Math.Min(startPoint.Y, currentPoint.Y);
                        int width = Math.Abs(currentPoint.X - startPoint.X);
                        int height = Math.Abs(currentPoint.Y - startPoint.Y);
                        e.Graphics.DrawRectangle(new Pen(Color.Green, penWidth) { DashStyle = DashStyle.Dash }, x, y, width, height);
                        break;
                    case DrawMode.Line:
                        e.Graphics.DrawLine(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, startPoint.X, startPoint.Y, currentPoint.X, currentPoint.Y);
                        break;
                    case DrawMode.Rectangle:
                        int x2 = Math.Min(startPoint.X, currentPoint.X);
                        int y2 = Math.Min(startPoint.Y, currentPoint.Y);
                        int width2 = Math.Abs(currentPoint.X - startPoint.X);
                        int height2 = Math.Abs(currentPoint.Y - startPoint.Y);
                        e.Graphics.DrawRectangle(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, x2, y2, width2, height2);
                        break;
                    case DrawMode.Polyline:
                        for (int i = 0; i < polylinePoints.Count()-1; i++)
                        {
                            if(polylinePoints.Count()>1) e.Graphics.DrawLine(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, polylinePoints[i].X, polylinePoints[i].Y, polylinePoints[i+1].X, polylinePoints[i+1].Y);
                        }
                        e.Graphics.DrawLine(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, polylinePoints[polylinePoints.Count()-1].X, polylinePoints[polylinePoints.Count()-1].Y, currentPoint.X, currentPoint.Y);
                        break;
                    case DrawMode.Circle:
                        int cx = Math.Min(startPoint.X, currentPoint.X);
                        int cy = Math.Min(startPoint.Y, currentPoint.Y);
                        int cwidth = Math.Abs(currentPoint.X - startPoint.X);
                        int cheight = Math.Abs(currentPoint.Y - startPoint.Y);
                        e.Graphics.DrawEllipse(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, cx, cy, cwidth, cheight);
                        break;
                    case DrawMode.Arc:
                        int ax = Math.Min(startPoint.X, currentPoint.X);
                        int ay = Math.Min(startPoint.Y, currentPoint.Y);
                        int awidth = Math.Abs(currentPoint.X - startPoint.X);
                        int aheight = Math.Abs(currentPoint.Y - startPoint.Y);
                        e.Graphics.DrawArc(new Pen(Color.Blue, penWidth) { DashStyle = DashStyle.Dash }, ax, ay, awidth, aheight, 0, 90);
                        break;
                }
            }
            
        }
        #endregion

        #region 弹窗
        private void 参数设置ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            参数窗口 dialog = new 参数窗口();
            //dialog.MdiParent = this;
            dialog.Show();
        }

        #endregion

        #region 操作面板
        private void btn_X_RVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, false, movesp);
        }

        private void btn_X_RVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_X_FVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, true, movesp);
        }

        private void btn_X_FVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Y_RVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, false, movesp);
        }

        private void btn_Y_RVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Y_FVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, true, movesp);
        }

        private void btn_Y_FVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Z_RVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, false, movesp);
        }

        private void btn_Z_RVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Z_FVmove_MouseDown(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, true, movesp);
        }

        private void btn_Z_FVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_U_RVmove_MouseDown(object sender, MouseEventArgs e)
        {
            //恢复U轴插补速度计算
            int iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, false, movesp);
        }

        private void btn_U_RVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_U_FVmove_MouseDown(object sender, MouseEventArgs e)
        {
            //恢复U轴插补速度计算
            int iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_HighSpeed;

            m_GloFn.m_ZmotionCard.AxisVmove(axisnum, true, movesp);
        }

        private void btn_U_FVmove_MouseUp(object sender, MouseEventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btnStopMove_Click(object sender, EventArgs e)
        {
            int iret = zmcaux.ZAux_Direct_Rapidstop(m_GloFn.m_ZmotionCard.g_handle, 2); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_Rapidstop", iret);
        }

        private void btn_Run_Click(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                MoveThread = new Thread(new ThreadStart(Thread_Run));
                MoveThread.Start();
            }
        }


        private void btn_Home_Click(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                HomeThread = new Thread(new ThreadStart(Thread_Home));
                HomeThread.Start();
            }
        }

        #endregion

        #region 线程
        public void Thread_Run()
        {
            WorkStart = DateTime.Now;
            RunStatus = "自动运行中";
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
            if (!m_GloFn.m_ZmotionCard.RunParaIni())
            {
                MessageBox.Show("前瞻参数设置失败");
                return;
            }
            //获取轨迹数组
            if (!m_GloFn.m_ZCad.ZcadArrayGet())
            {
                MessageBox.Show("获取轨迹失败");
                return;
            }
            //取消U轴插补速度计算
            int iret = 0;
            iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 0); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            //记录U轴坐标
            float RDpos = 0;
            iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U,ref RDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
            //解析轨迹下发
            if (m_GloFn.m_ZmotionCard.m_b3FileDown) m_GloFn.m_ZmotionCard.Z3pFile_Init(); //三次文件初始化
            else m_GloFn.m_ZmotionCard.CommandIni();

            List<Double> OriginalPos = new List<Double>();
            double Pos_x1, Pos_x2, Pos_z1, Pos_y1, Pos_y2, Pos_z2;
            double Pos_x1_2, Pos_x2_2, Pos_z1_2, Pos_y1_2, Pos_y2_2, Pos_z2_2;
            bool ifsplit = false;
            bool ifdownZ = false;
            for (int i = 0; i < m_GloFn.m_ZCad.m_nZCad_ArrayLen; i++)                //遍历数组
            {
                Pos_x1 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].x1;
                Pos_x2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].x2;
                Pos_z1 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].z1;
                Pos_y1 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].y1;
                Pos_y2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].y2;
                Pos_z2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].z2;
                ifsplit = false;
                if ((仅处理选中图形toolStripMenuItem.Checked == true) && (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nChoose == 0)) continue;
                switch (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nItemtype)
                {
                    case ZmotionCad.ZCAD_ITEMTYPE_VECTLine:    //线型
                        if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nInVectFrist == 1) || (ifdownZ))              //是否轨迹起点起始
                        {
                            ifdownZ = false;
                            double StartAngle = m_GloFn.m_ZmotionCard.CalculateAngleWithX(Pos_x1, Pos_y1, Pos_x2, Pos_y2);
                            //下发空移落刀指令
                            if (m_GloFn.m_ZmotionCard.m_b3FileDown) m_GloFn.m_ZmotionCard.Z3pFile_StartString(Pos_x1, Pos_y1, StartAngle, ref RDpos);
                            else m_GloFn.m_ZmotionCard.Command_StartString(Pos_x1, Pos_y1, StartAngle, ref RDpos);
                                OriginalPos.Clear();
                            //把起点存下来
                            OriginalPos.Add(Pos_x1);
                            OriginalPos.Add(Pos_y1);
                        }
                        OriginalPos.Add(Pos_x2); //记录过程点
                        OriginalPos.Add(Pos_y2);  
                        if (i + 1 < m_GloFn.m_ZCad.m_nZCad_ArrayLen)
                        {
                            Pos_x1_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].x1;
                            Pos_x2_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].x2;
                            Pos_z1_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].z1;
                            Pos_y1_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].y1;
                            Pos_y2_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].y2;
                            Pos_z2_2 = m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].z2;
                            //大于停止角就抬刀
                            if (Math.Abs(m_GloFn.m_ZmotionCard.CalculateAngle(Pos_x1, Pos_y1, Pos_x2, Pos_y2, Pos_x1_2, Pos_y1_2, Pos_x2_2, Pos_y2_2)) > m_GloFn.m_ZmotionCard.m_fStopAngle) ifsplit = true;
                            //判断下个点是否空移点
                            if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i + 1].m_nInVectFrist == 1) || (ifsplit))             //下条运动为空移点，需要抬刀
                            {
                                if (ifsplit == false)
                                {
                                    OriginalPos.Add(Pos_x2); //记录过程点
                                    OriginalPos.Add(Pos_y2);
                                }
                                //下发加工轨迹
                                m_GloFn.m_ZmotionCard.SmoothByZTrackDown(OriginalPos.ToArray(), ref RDpos);
                                //下发抬刀动作
                                if (m_GloFn.m_ZmotionCard.m_b3FileDown) m_GloFn.m_ZmotionCard.Z3pFile_EndString(Pos_x2, Pos_y2);
                                else m_GloFn.m_ZmotionCard.Command_EndString(Pos_x2, Pos_y2);
                                if (ifsplit)
                                {
                                    ifdownZ = true;
                                    ifsplit = false;
                                }
                            }
                        }
                        if (i == m_GloFn.m_ZCad.m_nZCad_ArrayLen - 1)
                        {
                            //下发加工轨迹
                            m_GloFn.m_ZmotionCard.SmoothByZTrackDown(OriginalPos.ToArray(), ref RDpos);
                            //下发抬刀动作
                            if (m_GloFn.m_ZmotionCard.m_b3FileDown) m_GloFn.m_ZmotionCard.Z3pFile_EndString(Pos_x2, Pos_y2);
                            else m_GloFn.m_ZmotionCard.Command_EndString(Pos_x2, Pos_y2);
                            if (ifsplit)
                            {
                                ifdownZ = true;
                                ifsplit = false;
                            }
                        }
                        break;
                    default:
                        break;
                }
            }
            if (m_GloFn.m_ZmotionCard.m_b3FileDown) m_GloFn.m_ZmotionCard.Z3pFile_End(); //三次文件结束
            //等待3次文件结束
            while (true)
            {
                int runstatus = 0;
                StringBuilder cmdbuffack = new StringBuilder(2048);
                iret = zmcaux.ZAux_DirectCommand(m_GloFn.m_ZmotionCard.g_handle,$"?PROC_STATUS({m_GloFn.m_ZmotionCard.Z3P_FILE_TASK})", cmdbuffack,2048); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_DirectCommand", iret);
                runstatus = Convert.ToInt16(cmdbuffack.ToString());
                if (runstatus == 0) break;
            }
            //等待运动结束
            while (true)
            {
                int idle = 0;
                iret = zmcaux.ZAux_Direct_GetIfIdle(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref idle); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetIfIdle", iret);
                if (idle != 0) break;
            }
            //恢复U轴插补速度计算
            iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            RunStatus = "待机";
        }

        public void Thread_Home()
        {
            RunStatus = "回原中";
            //恢复U轴插补速度计算
            int iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            if (m_GloFn.m_ZmotionCard.AllAxisHome()) MessageBox.Show("回原成功");
            else MessageBox.Show("回原失败");
            RunStatus = "待机";
        }

        private void btn_AutoStop_Click(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                StringBuilder cmdbuffack = new StringBuilder(2048);
                int iret = zmcaux.ZAux_Execute(m_GloFn.m_ZmotionCard.g_handle, $"STOPTASK {m_GloFn.m_ZmotionCard.Z3P_FILE_TASK}", cmdbuffack, 2048); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Execute", iret);
                if (MoveThread != null && MoveThread.IsAlive)
                {
                    MoveThread.Abort(); // 强制结束线程
                    MoveThread = null;  // 重置线程变量
                }
                ;
                if (HomeThread != null && HomeThread.IsAlive)
                {
                    HomeThread.Abort(); // 强制结束线程
                    HomeThread = null;  // 重置线程变量
                }
                ;
                iret = zmcaux.ZAux_Direct_Rapidstop(m_GloFn.m_ZmotionCard.g_handle, 2); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_Rapidstop", iret);
                while (true)
                {
                    int idle = 0;
                    iret = zmcaux.ZAux_Direct_GetIfIdle(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref idle); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetIfIdle", iret);
                    if (idle != 0) break;
                }
                //恢复U轴插补速度计算
                iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
                iret = zmcaux.ZAux_Execute(m_GloFn.m_ZmotionCard.g_handle, $"ZSMOOTH_END()AXIS({m_GloFn.m_ZmotionCard.m_nAxis_X})", cmdbuffack, 2048); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Execute", iret);
                RunStatus = "待机";
            }
        }
        #endregion

        private void 仅处理选中图形toolStripMenuItem_Click(object sender, EventArgs e)
        {
            仅处理选中图形toolStripMenuItem.Checked = !仅处理选中图形toolStripMenuItem.Checked;
        }

        private void tabControl1_Selected(object sender, TabControlEventArgs e)
        {
            if (tabControl1.SelectedIndex == 2 || tabControl1.SelectedIndex == 3)
            {
                if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
                {
                    string basicCode = "";
                    string gcode = "";
                    ZGCode.CadArraytoCode(m_GloFn.m_ZCad.m_ZCad_ArrayInfo, ref basicCode, ref gcode, 仅处理选中图形toolStripMenuItem.Checked,true, CadShow.Width, CadShow.Height);
                    txt_Basic.Text = basicCode;
                    txt_GCode.Text = gcode;
                }
            }
        }
    }
}
