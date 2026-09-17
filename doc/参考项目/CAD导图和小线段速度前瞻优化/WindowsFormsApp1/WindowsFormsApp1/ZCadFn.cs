using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using cszmcaux;
using WindowsFormsApp1;
using ZmotionCadDll;
using static System.Windows.Forms.AxHost;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.StartPanel;
using static ZmotionCadDll.ZmotionCad;

namespace WindowsFormsApp1
{
    public class ZCadFn
    {
        #region 正运动CAD库参数
        //连接板卡解锁高级CAD功能
        public IntPtr g_handle; //句柄
        //导出轨迹数组
        public ZmotionCad.Struct_ZCad_Array[] m_ZCad_ArrayInfo;
        public int m_nZCad_ArrayLen = 0;
        //是否导入文件
        public bool m_bImportFile = false;
        //文件路径
        public string m_strFilePath;
        //控件和轨迹转换比例和偏移
        public double m_dUnitsPerMm, m_dTranX, m_dTranY;
        //圆弧转小线段拆分精度
        public double m_refDistance = 0.001;
        //操作时候缩放比例
        public double m_dZoomFactor = 1.0;
        //选中的图元数量
        public int m_nChooseVectNum = 0;
        //生成的闭合图元数量
        public int m_nCloseVectNum = 0;

        public bool m_bInited = false;
        #endregion

        #region 绘图相关变量
        //Cad控件比例
        public double m_dScale = 0.0;
        //定义一个用于保存即时图像的位图
        public Bitmap m_BitImage;
        public Graphics g;
        #endregion

        #region 错误码解析(根据指令返回值判断错误)
        //非零即是有问题,具体含义要看手册,例程先不解析只判断正不正常
        public void CommandHandler(string strCmd, int sRtn)
        {
            string str = "";
            if (sRtn != 0)
            {
                str = string.Format("{0} return code is {1} ！", strCmd, sRtn);
                MessageBox.Show(str);
            }
        }
        #endregion

        #region 初始化CAD
        public bool ZCadIni(string strIpAddress)
        {
            int iret = 0;
            //打开运动控制器(ip"192.168.0.11" 正运动控制卡 ; ip"127.0.0.1" 正运动仿真器)
            iret += ZmotionCad.ZMotionCadArray_OpenEth(strIpAddress, out g_handle);
            //设置CAD参数

            //返回结果：如果运动控制指令返回值为0，初始化成功
            return iret == 0 ? m_bInited = true : m_bInited = false;
        }
        #endregion

        #region 导入CAD文件
        public bool ZcadReadFile(string strFilePath)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            //设置文件路径
            m_strFilePath = strFilePath;
            int iret = 0;
            //曲线强制转换为小线段
            iret += ZmotionCad.ZMotionCadArray_ImportVectGraph(strFilePath, 1024, 0, m_refDistance); CommandHandler("ZMotionCadArray_ImportVectGraph", iret);
            //导入时候缩放还原成1：1
            m_dZoomFactor = 1;
            return iret == 0 ? m_bImportFile = true : m_bImportFile = false;
        }
        #endregion

        #region 获得轨迹数组
        public bool ZcadArrayGet()
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            //判断是否导入文件
            if (!m_bImportFile)
                return false;  //-1代表初始化未成功
            int iret = 0;
            //获取数组长度
            iret += ZmotionCad.ZMotionCadArray_GetVectNum(ref m_nZCad_ArrayLen); CommandHandler("ZMotionCadArray_GetVectNum", iret);
            m_ZCad_ArrayInfo = new ZmotionCad.Struct_ZCad_Array[m_nZCad_ArrayLen];
            //获取图形数据
            iret += ZmotionCad.ZMotionCadArray_GetVectArray(ref m_ZCad_ArrayInfo[0], m_nZCad_ArrayLen); CommandHandler("ZMotionCadArray_GetVectArray", iret);
            //遍历图元数量
            m_nChooseVectNum = 0;
            m_nCloseVectNum = 0;
            for (int i = 0; i < m_nZCad_ArrayLen; i++)                //遍历数组
            {
                if ((m_ZCad_ArrayInfo[i].m_nInVectFrist == 1))     //是曲线起始
                {
                    if (m_ZCad_ArrayInfo[i].m_nChoose == 1)                 //是否选中
                    {

                        m_nChooseVectNum++;     //选中数量
                    }
                    m_nCloseVectNum++;      //封闭图形数量
                }
            }
            if (iret != 0) return false;
            return true;
        }
        #endregion

        #region 计算CAD图纸和PicBoX控件比例
        public bool ZcadPicBoxMath(int picboxWidth,int picboxHeight)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            //判断是否导入文件
            if (!m_bImportFile)
                return false;  //-1代表初始化未成功
            int iret = 0;
            float Image_Left, Image_bottom, Image_Width, Image_Height;
            Image_Left = 0;
            Image_bottom = 0;
            Image_Width = 0;
            Image_Height = 0;

            float PicHeight = picboxWidth - 10;
            float PicWidth = picboxHeight - 10;

            iret += ZmotionCad.ZMotionCadArray_GetRange(ref Image_Left, ref Image_bottom, ref Image_Width, ref Image_Height, 0.05); CommandHandler("ZMotionCadArray_GetRange", iret);
            if (Image_Width < 0.0001 && Image_Height < 0.0001)
            {
                Image_Left = (float)0.0;
                Image_bottom = (float)0.0;
                Image_Width = (float)100.0;
                Image_Height = (float)100.0;
            }

            double ObjectPixHeight, ObjectPixWidth;
            if (Image_Width * PicHeight <= Image_Height * PicWidth)
            {
                ObjectPixHeight = PicHeight;
                ObjectPixWidth = ObjectPixHeight * Image_Width / Image_Height;
            }
            else
            {
                ObjectPixWidth = PicWidth;
                ObjectPixHeight = ObjectPixWidth * Image_Height / Image_Width;
            }
            
            m_dScale = ObjectPixHeight / Image_Height;
            m_dUnitsPerMm = m_dScale * m_dZoomFactor;

            //偏移
            m_dTranX = (picboxWidth - ObjectPixWidth) / 2 - Image_Left * m_dScale;
            m_dTranY = (picboxHeight - ObjectPixHeight) / 2 - Image_bottom * m_dScale;

            if (iret != 0) return false;
            return true;
        }
        #endregion

        #region 绘制轨迹
        public bool ZcadShowPic(int picboxWidth, int picboxHeight,bool bCoorDinate,bool bShowNum,bool bShowShiftMove,bool bShowStartPoint,bool bShowArrow,float curXpos,float curYpos,float curRDpos)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            //判断是否导入文件
            if (!m_bImportFile)
                return false;  //-1代表初始化未成功
            int iret = 0;

            //记录原始偏移，实际绘图时候不需要计算偏移
            double dTranX = m_dTranX;
            double dTranY = m_dTranY;
            if (!ZcadPicBoxMath(picboxWidth, picboxHeight))
            {
                //还原
                m_dTranX = dTranX;
                m_dTranY = dTranY;
                return false; 
            }
            m_dTranX = dTranX;
            m_dTranY = dTranY;

                   
            g.Clear(Color.Black);
            

            //绘制坐标系
            if (bCoorDinate)    
            {
                //绘制坐标系
                g.DrawLine(new Pen(Color.Red, 1), (int)(0 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY), (int)picboxWidth, picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY));
                g.DrawLine(new Pen(Color.Green, 1), (int)(0 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY), (int)(0 * m_dUnitsPerMm + m_dTranX), 0);
                //原点
                g.DrawRectangle(new Pen(Color.White, 1), (int)(-10 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(10 * m_dUnitsPerMm + m_dTranY), (int)(20 * m_dUnitsPerMm), (int)(20 * m_dUnitsPerMm));
                //标注XY方向
                g.DrawLine(new Pen(Color.White, 1), (int)(0 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY), (int)(0 * m_dUnitsPerMm + m_dTranX + 128), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY));
                g.DrawLine(new Pen(Color.White, 1), (int)(0 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY), (int)(0 * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY + 128));
                //标注XY字符
                Draw_String((int)(0 * m_dUnitsPerMm + m_dTranX + 124), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY + 11), "X");
                Draw_String((int)(0 * m_dUnitsPerMm + m_dTranX - 9), picboxHeight - (int)(0 * m_dUnitsPerMm + m_dTranY + 150), "Y");
            }

            //记录轨迹距离用来绘制箭头
            float TotalDis = 0;
            //记录上一个点XY
            double PrePosx, PrePosy;
            PrePosx = m_ZCad_ArrayInfo[0].x1 * m_dUnitsPerMm + m_dTranX;
            PrePosy = picboxHeight - (m_ZCad_ArrayInfo[0].y1 * m_dUnitsPerMm + m_dTranY);
            
            //闭合曲线数量
            int iCloseLine = 0;
            int iCloseChoose = 0;
            Pen My_Pen = new Pen(Color.White, 1);              //画笔颜色,宽度;
            for (int i = 0; i < m_nZCad_ArrayLen; i++)                //遍历数组
            {
                double dXPrevPos_x1, dXPrevPos_x2, dXPrevPos_z1, dXPrevPos_y1, dXPrevPos_y2, dXPrevPos_z2;
                //转换到对应绘图坐标上
                dXPrevPos_x1 = m_ZCad_ArrayInfo[i].x1 * m_dUnitsPerMm + m_dTranX;
                dXPrevPos_x2 = m_ZCad_ArrayInfo[i].x2 * m_dUnitsPerMm + m_dTranX;
                dXPrevPos_z1 = m_ZCad_ArrayInfo[i].z1 / 3.141596 * 180;
                dXPrevPos_y1 = picboxHeight - (m_ZCad_ArrayInfo[i].y1 * m_dUnitsPerMm + m_dTranY);
                dXPrevPos_y2 = picboxHeight - (m_ZCad_ArrayInfo[i].y2 * m_dUnitsPerMm + m_dTranY);
                dXPrevPos_z2 = m_ZCad_ArrayInfo[i].z2 / 3.141596 * 180;
                //记录起点位置
                double Start_Pos_x, Start_Pos_y;    
                //判断小段类型
                switch (m_ZCad_ArrayInfo[i].m_nItemtype)
                {
                    case ZmotionCad.ZCAD_ITEMTYPE_VECT:        //此处开始是曲线类型 
                        break;

                    case ZmotionCad.ZCAD_ITEMTYPE_VECTPoint:   //点
                        if (m_ZCad_ArrayInfo[i].m_nEmptyMove != 0)
                        {
                            //单独点目前没判断,可能cad上有单独点图形会漏
                            //Draw_DottedLine((int)dXPrevPos_x1, (int)dXPrevPos_y1, (int)dXPrevPos_x2, (int)dXPrevPos_y2);
                        }
                        break;
                    case ZmotionCad.ZCAD_ITEMTYPE_VECTLine:    //线型

                        if (m_ZCad_ArrayInfo[i].m_nInVectFrist == 1)                 //是否曲线起始
                        {
                            if (m_ZCad_ArrayInfo[i].m_nChoose == 1)                 //是否选中
                                iCloseChoose += 1;
                            Start_Pos_x = m_ZCad_ArrayInfo[i].m_dGetStartX * m_dUnitsPerMm + m_dTranX;
                            Start_Pos_y = picboxHeight - (m_ZCad_ArrayInfo[i].m_dGetStartY * m_dUnitsPerMm + m_dTranY);
                            //显示每段闭合轨迹序号
                            if (bShowNum)
                            {
                                Draw_String((int)Start_Pos_x, (int)Start_Pos_y, iCloseLine.ToString());          //标记数字
                            }

                            //显示空移
                            if (bShowShiftMove)
                            {
                                My_Pen = new Pen(Color.Gray, (float)0.1);              //画笔颜色,宽度
                                My_Pen.DashPattern = new float[] { 3, 3 };                                     //设置短划线和空白部分的数组
                                g.DrawLine(My_Pen, (int)PrePosx, (int)PrePosy, (int)dXPrevPos_x1, (int)dXPrevPos_y1);

                            }
                            iCloseLine++;
                        }
                        //是否选中,确定画笔颜色
                        if (m_ZCad_ArrayInfo[i].m_nChoose == 1)                 
                        {
                            My_Pen = new Pen(Color.Red, 1);              //画笔颜色,宽度

                        }
                        else
                        {
                            My_Pen = new Pen(Color.White, 1);              //画笔颜色,宽度     
                        }
                        // 计算线段长度
                        float dx = (int)dXPrevPos_x1 - (int)dXPrevPos_x2;
                        float dy = (int)dXPrevPos_y1 - (int)dXPrevPos_y2;
                        float dis = (float)Math.Sqrt(dx * dx + dy * dy);
                        TotalDis += dis;

                        //是否绘制起点
                        if (bShowStartPoint)
                        {
                            if (m_ZCad_ArrayInfo[i].m_nChoose == 1)
                                g.FillEllipse(Brushes.Red, (float)(dXPrevPos_x1 - 2), (float)(dXPrevPos_y1 - 2), 4, 4);
                            else
                                g.FillEllipse(Brushes.White, (float)(dXPrevPos_x1 - 2), (float)(dXPrevPos_y1 - 2), 4, 4);
                        }
                        //是否显示箭头，如果距离超过50间隔就画一个箭头
                        if ((TotalDis > 50) && (bShowArrow))
                        {
                            Draw_Arrow(My_Pen,(int)dXPrevPos_x1, (int)dXPrevPos_y1, (int)dXPrevPos_x2, (int)dXPrevPos_y2, 5, true);
                            TotalDis = 0;
                        }
                        else
                        {
                            g.DrawLine(My_Pen, (int)dXPrevPos_x1, (int)dXPrevPos_y1, (int)dXPrevPos_x2, (int)dXPrevPos_y2);
                        }

                        //记录结束点坐标
                        PrePosx = dXPrevPos_x2;
                        PrePosy = dXPrevPos_y2;
                        break;

                    default:

                        break;

                }

            }
            //绘制当前坐标
            
            g.FillEllipse(Brushes.Green, (int)((curXpos) * m_dUnitsPerMm + m_dTranX) - 5, picboxHeight - (int)((curYpos) * m_dUnitsPerMm + m_dTranY)- 5, (int)(10), (int)(10));
            //绘制R轴旋转方向(0度时候朝向X轴正方向,逆时针旋转)
            float RPosIn360 = (float)ZmotionCard.NormalizeAngle(curRDpos);
            float endx, endy;
            endx = (float)(curXpos + (5 )/ m_dUnitsPerMm * Math.Cos(Math.PI * curRDpos / 180));
            endy = (float)(curYpos + (5) / m_dUnitsPerMm * Math.Sin(Math.PI * curRDpos / 180));
            Draw_Arrow(new Pen(Color.Red, 1), (int)((curXpos) * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)((curYpos) * m_dUnitsPerMm + m_dTranY), (int)((endx) * m_dUnitsPerMm + m_dTranX), picboxHeight - (int)((endy) * m_dUnitsPerMm + m_dTranY), 5, false);
            if (iret != 0) return false;
            return true;
        }
        #endregion

        #region 绘制工具
        //画字符
        public void Draw_String(int x_pos, int y_pos, String Str_Text)
        {
            Font font = new Font("宋体", 16f);
            Brush brush = Brushes.White;
            g.DrawString(Str_Text, font, brush, x_pos, y_pos);
        }

        //画箭头
        private void Draw_Arrow(Pen My_Pen, int startx, int starty, int endx, int endy, int size, bool bMid)
        {
            // 计算箭头参数
            float arrowLength = 8 + My_Pen.Width * 1.5f;  // 箭头长度随线宽变化
            float arrowAngle = 45;  // 箭头角度

            // 计算线段角度
            float dx = endx - startx;
            float dy = endy - starty;
            float lineLength = (float)Math.Sqrt(dx * dx + dy * dy);

            if (lineLength == 0) return;

            // 单位向量
            float ux = dx / lineLength;
            float uy = dy / lineLength;

            // 箭头点1
            float angle1 = (float)(Math.Atan2(uy, ux) - arrowAngle * Math.PI / 180);
            float ax1 = endx - arrowLength * (float)Math.Cos(angle1);
            float ay1 = endy - arrowLength * (float)Math.Sin(angle1);

            // 箭头点2
            float angle2 = (float)(Math.Atan2(uy, ux) + arrowAngle * Math.PI / 180);
            float ax2 = endx - arrowLength * (float)Math.Cos(angle2);
            float ay2 = endy - arrowLength * (float)Math.Sin(angle2);
            g.DrawLine(My_Pen, startx, starty, endx, endy);
            // 绘制箭头
            g.DrawLine(My_Pen, new Point(endx, endy), new Point((int)ax1, (int)ay1));
            g.DrawLine(My_Pen, new Point(endx, endy), new Point((int)ax2, (int)ay2));
        }
        #endregion

        #region 小线段转换
        /// <summary>
        /// 样条转换成小线段
        /// </summary>
        /// <param name="handle">控制器句柄</param>
        /// <param name="pXCp">控制点x坐标数组，参考dxf文件中10编号的值</param>
        /// <param name="pYCp">控制点y坐标数组，参考dxf文件中20编号的值</param>
        /// <param name="pXKp">平滑点x坐标数组，参考dxf文件中11编号的值</param>
        /// <param name="pYKp">平滑点y坐标数组，参考dxf文件中21编号的值</param>
        /// <param name="pKnoteLengh">节长度，每节一个，参考dxf文件中40编号的值</param>
        /// <param name="nCountK">节点数，参考dxf文件中72编号的值</param>
        /// <param name="nCountC">控制点数，参考dxf文件中73编号的值</param>
        /// <param name="IfClose"> 是否闭合，参考dxf文件中70编号的值，1表示闭合，否则输入0</param>
        /// <param name="CurveSPlineType">曲线的类型，参考dxf文件中$SPLINETYPE标识下70的值</param>
        /// <param name="SPLineInsertNum">每一个样条的线段数，参考dxf文件中$SPLINESEGS标识下70的值</param>
        /// <param name="refDistance">参考精度</param>
        /// Output
        /// <param name="pNewXpos">转换后的x坐标数组</param>
        /// <param name="pNewYpos">转换后的y坐标数组</param>
        /// <param name="nGetNum">转换后的点的数量，输入-1时不输出坐标，仅输出转换后的点的数量</param>
        /// <returns>错误码</returns>
        [DllImport("ZmotionScanLaser.dll", EntryPoint = "ZMotionOptimize_TransSplineSeges", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZMotionOptimize_TransSplineSeges(IntPtr handle, double[] pXCp, double[] pYCp, double[] pXKp, double[] pYKp, double[] pKnoteLengh, int nCountK, int nCountC,
            int IfClose, int CurveSPlineType, int SPLineInsertNum, double refDistance, double[] pNewXpos, double[] pNewYpos, ref int nGetNum);

        /*************************************************************
        Description:    // 贝塞尔转换成小线段
        Input:          //handle     控制器句柄
                        //pXpos      x坐标数组
                        //pYpos      y坐标数组
				        //nPosNum    输入的点的数量
				        //refDistance参考精度
        Output:         //pNewXpos   转换后的x坐标数组
                        //pNewYpos   转换后的y坐标数组
				        //nGetNum    转换后的点的数量，输入-1时不输出坐标，仅输出转换后的点的数量
        Return:         //错误码
        *************************************************************/
        /// <summary>
        /// 贝塞尔转换成小线段
        /// </summary>
        /// <param name="handle">控制器句柄</param>
        /// <param name="pXpos">x坐标数组</param>
        /// <param name="pYpos">y坐标数组</param>
        /// <param name="nPosNum">输入的点的数量</param>
        /// <param name="refDistance">参考精度</param>
        /// Output
        /// <param name="pNewXpos">转换后的x坐标数组</param>
        /// <param name="pNewYpos">转换后的y坐标数组</param>
        /// <param name="nGetNum">转换后的点的数量，输入-1时不输出坐标，仅输出转换后的点的数量</param>
        /// <returns></returns>
        [DllImport("ZmotionScanLaser.dll", EntryPoint = "ZMotionOptimize_TransBezierSeges", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZMotionOptimize_TransBezierSeges(IntPtr handle, double[] pXpos, double[] pYpos, int nPosNum, double refDistance, double[] pNewXpos, double[] pNewYpos, ref int nGetNum);

        /// <summary>
        ///  圆/圆弧转换成小线段
        /// </summary>
        /// <param name="handle">控制器句柄</param>
        /// <param name="dXposStart">外接矩形的起点x</param>
        /// <param name="dYposStart">外接矩形的起点y</param>
        /// <param name="dXposEnd">外接矩形的终点x</param>
        /// <param name="dYposEnd">外接矩形的终点y</param>
        /// <param name="dZ1">起始弧度</param>
        /// <param name="dZ2">转过的弧度（顺时针为正，逆时针为负）</param>
        /// <param name="refDistance">参考精度</param>
        /// output
        /// <param name="pNewXpos">转换后的x坐标数组</param>
        /// <param name="pNewYpos">转换后的y坐标数组</param>
        /// <param name="nGetNum">转换后的点的数量，输入-1时不输出坐标，仅输出转换后的点的数量</param>
        /// <returns></returns>
        [DllImport("ZmotionScanLaser.dll", EntryPoint = "ZMotionOptimize_TransArcSeges", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZMotionOptimize_TransArcSeges(IntPtr handle, double dXposStart, double dYposStart, double dXposEnd, double dYposEnd, double dZ1, double dZ2,
            double refDistance, double[] pNewXpos, double[] pNewYpos, ref int nGetNum);

        /// <summary>
        /// 椭圆/椭圆弧转换成小线段
        /// </summary>
        /// <param name="handle">控制器句柄</param>
        /// <param name="dXposStart">外接矩形的起点x</param>
        /// <param name="dYposStart">外接矩形的起点y</param>
        /// <param name="dXposEnd">外接矩形的终点x</param>
        /// <param name="dYposEnd">外接矩形的终点y</param>
        /// <param name="dRotate">椭圆旋转的角度</param>
        /// <param name="dSide41">开始参数, 参考dxf文件中41编号的值</param>
        /// <param name="dSide42">结束参数, 参考dxf文件中42编号的值</param>
        /// <param name="dSide230">拉伸方向的Z值，dxf文件中230编号的值</param>
        /// <param name="refDistance">参考精度</param>
        /// Output
        /// <param name="pNewXpos">转换后的x坐标数组</param>
        /// <param name="pNewYpos">转换后的y坐标数组</param>
        /// <param name="nGetNum">转换后的点的数量，输入-1时不输出坐标，仅输出转换后的点的数量</param>
        /// <returns></returns>
        [DllImport("ZmotionScanLaser.dll", EntryPoint = "ZMotionOptimize_TransEllipseSeges", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZMotionOptimize_TransEllipseSeges(IntPtr handle, double dXposStart, double dYposStart, double dXposEnd, double dYposEnd, double dRotate,
            double dSide41, double dSide42, double dSide230, double refDistance, double[] pNewXpos, double[] pNewYpos, ref int nGetNum);

        #endregion
    }


}
