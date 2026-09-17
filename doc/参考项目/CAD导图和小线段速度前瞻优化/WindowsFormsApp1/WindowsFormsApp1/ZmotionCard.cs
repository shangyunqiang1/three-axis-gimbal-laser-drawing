using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using cszmcaux;
using ns_ZTrackSmooth;

namespace WindowsFormsApp1
{
    internal class ZmotionCard
    {
        #region 正运动板卡参数
        //连接板卡
        public IntPtr g_handle; //句柄

        //轴号
        public const int m_AxisNum = 4; //轴的数量
        public int m_nAxis_X = 0;
        public int m_nAxis_Y = 1;
        public int m_nAxis_Z = 2;
        public int m_nAxis_U = 3;

        //一圈脉冲数
        public int m_nAxis_X_OnePul = 10000;
        public int m_nAxis_Y_OnePul = 10000;
        public int m_nAxis_Z_OnePul = 10000;
        public int m_nAxis_U_OnePul = 10000;

        //减速比
        public double m_dAxis_X_Ratio = 1;
        public double m_dAxis_Y_Ratio = 1;
        public double m_dAxis_Z_Ratio = 1;
        public double m_dAxis_U_Ratio = 1;

        //脉冲比例,用来计算units
        //比如X轴丝杆导程为10，一圈脉冲数为10000,减速比为1,Lead设置10.实际units为10000*1/10(一圈脉冲数*减速比/脉冲比例)对应1mm
        public double m_dAxis_X_Lead = 10;   //一般模组直接填丝杆导程
        public double m_dAxis_Y_Lead = 10;
        public double m_dAxis_Z_Lead = 10;
        public double m_dAxis_U_Lead = 10;   //旋转电机因为单位最好换算成度，比例填360

        //轴运动速度,加速度,减速度
        public double m_dAxis_X_HighSpeed = 500;    //X轴高速,单位mm/s
        public double m_dAxis_X_NormalSpeed = 100;    //X轴中速,单位mm/s
        public double m_dAxis_X_LowSpeed = 10;    //X轴低速,单位mm/s
        public double m_dAxis_X_Acc = 1000;     //X轴运动加速度mm/s^2
        public double m_dAxis_X_Dec = 1000;     //X轴运动减速度mm/s^2

        public double m_dAxis_Y_HighSpeed = 500;    //Y轴高速,单位mm/s
        public double m_dAxis_Y_NormalSpeed = 100;    //Y轴中速,单位mm/s
        public double m_dAxis_Y_LowSpeed = 10;    //Y轴低速,单位mm/s
        public double m_dAxis_Y_Acc = 1000;     //Y轴运动加速度mm/s^2
        public double m_dAxis_Y_Dec = 1000;     //Y轴运动减速度mm/s^2

        public double m_dAxis_Z_HighSpeed = 500;    //Z轴高速,单位mm/s
        public double m_dAxis_Z_NormalSpeed = 100;    //Z轴中速,单位mm/s
        public double m_dAxis_Z_LowSpeed = 10;    //Z轴低速,单位mm/s
        public double m_dAxis_Z_Acc = 1000;     //Z轴运动加速度mm/s^2
        public double m_dAxis_Z_Dec = 1000;     //Z轴运动减速度mm/s^2

        public double m_dAxis_U_HighSpeed = 500;    //U轴高速,单位度/s
        public double m_dAxis_U_NormalSpeed = 100;    //U轴中速,单位度/s
        public double m_dAxis_U_LowSpeed = 10;    //U轴低速,单位度/s
        public double m_dAxis_U_Acc = 1000;     //U轴运动加速度度/s^2
        public double m_dAxis_U_Dec = 1000;     //U轴运动减速度度/s^2

        //加减速时间,加减速过程S曲线设置0-250毫秒，设置后加减速过程会延长相应的时间
        public int m_nAxis_X_Sramp = 100;
        public int m_nAxis_Y_Sramp = 100;
        public int m_nAxis_Z_Sramp = 100;
        public int m_nAxis_U_Sramp = 100;

        //软限位,设置比较大的值代表取消软限位
        public double m_dAxis_X_Fs = 200000;    //X轴正向软限位,单位mm
        public double m_dAxis_X_Rs = -200000;   //X轴负向软限位,单位mm

        public double m_dAxis_Y_Fs = 200000;    //Y轴正向软限位,单位mm
        public double m_dAxis_Y_Rs = -200000;   //Y轴负向软限位,单位mm

        public double m_dAxis_Z_Fs = 200000;    //Z轴正向软限位,单位mm
        public double m_dAxis_Z_Rs = -200000;   //Z轴负向软限位,单位mm

        public double m_dAxis_U_Fs = 200000;    //U轴正向软限位,单位度
        public double m_dAxis_U_Rs = -200000;   //U轴负向软限位,单位度

        //原点正负硬限位,绑定对应in口，-1代表未绑定
        public int m_nAxis_X_DatumIn = -1;    //X轴原点
        public int m_nAxis_X_FwdIn = -1;    //X轴正硬限位
        public int m_nAxis_X_RevIn = -1;    //X轴负硬限位

        public int m_nAxis_Y_DatumIn = -1;    //X轴原点
        public int m_nAxis_Y_FwdIn = -1;    //X轴正硬限位
        public int m_nAxis_Y_RevIn = -1;    //X轴负硬限位

        public int m_nAxis_Z_DatumIn = -1;    //X轴原点
        public int m_nAxis_Z_FwdIn = -1;    //X轴正硬限位
        public int m_nAxis_Z_RevIn = -1;    //X轴负硬限位

        public int m_nAxis_U_DatumIn = -1;    //X轴原点
        public int m_nAxis_U_FwdIn = -1;    //X轴正硬限位
        public int m_nAxis_U_RevIn = -1;    //X轴负硬限位

        //快减减速度,急停和异常时候减速度
        public double m_dAxis_X_FastDec = 100000;   //单位mm/s^2
        public double m_dAxis_Y_FastDec = 100000;   //单位mm/s^2
        public double m_dAxis_Z_FastDec = 100000;   //单位mm/s^2
        public double m_dAxis_U_FastDec = 100000;   //单位度/s^2

        //回原方式和回原偏移
        //回原方式分驱动器回原和控制器回原，通过IfBusDatum区分,0-控制器回零,1-驱动器回零
        public bool m_bAxis_X_BusDatum = false;
        public int m_nAxis_X_DatumType = 0;     //X轴回原方式
        public double m_dAxis_X_DatumOffset = 0;    //X轴回原偏移,单位mm
        public double m_dAxis_X_DatumSpeed = 100;   //回原速度
        public double m_dAxis_X_Creep = 2;      //回原低速

        public bool m_bAxis_Y_BusDatum = false;
        public int m_nAxis_Y_DatumType = 0;     //Y轴回原方式
        public double m_dAxis_Y_DatumOffset = 0;    //Y轴回原偏移,单位mm
        public double m_dAxis_Y_DatumSpeed = 100;   //回原速度
        public double m_dAxis_Y_Creep = 2;      //回原低速

        public bool m_bAxis_Z_BusDatum = false;
        public int m_nAxis_Z_DatumType = 0;     //Z轴回原方式
        public double m_dAxis_Z_DatumOffset = 0;    //Z轴回原偏移,单位mm
        public double m_dAxis_Z_DatumSpeed = 100;   //回原速度
        public double m_dAxis_Z_Creep = 2;      //回原低速

        public bool m_bAxis_U_BusDatum = false;
        public int m_nAxis_U_DatumType = 0;     //U轴回原方式
        public double m_dAxis_U_DatumOffset = 0;    //U轴回原偏移,单位度
        public double m_dAxis_U_DatumSpeed = 100;   //回原速度
        public double m_dAxis_U_Creep = 2;      //回原低速


        public bool m_bInited = false;
        public bool m_bHomeed = false;
        //配置文件读写File
        File m_File = new File();
        #endregion

        #region 连续插补参数
        //空移参数
        public float m_fCMoveSpeed = 1500;
        public float m_fCMoveAccel = 150000;
        public float m_fCMoveDecel = 150000;
        public float m_fCMoveSramp = 100;
        public float m_fCMoveJerk = 0;

        //加工参数
        public float m_fXYSpeed = 1500;
        public float m_fXYAccel = 150000;
        public float m_fXYDecel = 150000;
        public float m_fXYSramp = 100;
        public float m_fXYJerk = 0;

        //抬落刀
        public float m_fZSpeed = 1500;
        public float m_fZAccel = 150000;
        public float m_fZDecel = 150000;
        public float m_fZSramp = 100;
        public float m_fZJerk = 0;

        //抬落刀设置
        public float m_fZSafePos = 0;   //抬刀安全高度
        public float m_fZDownPos = 0;   //落刀高度

        //暂存设置速度
        public float m_dSetSpeed = 1000;

        //控制器前瞻设置
        public int m_nCornerMode = 0;       //对应控制器Corner_Mode设置
        public float m_fDecelAngle = 30;    //减速角
        public float m_fStopAngle = 30;     //停止角
        public float m_fZsmooth = 2;        //倒角半径
        public float m_fLimitR = 200;       //小圆限速参考曲率半径，小于这个曲率半径开始限速
        public float m_fLimitRMinSp = 120;  //小圆限速限速最小值，限速不会低于这个速度

        //ZTrackSmooth函数前瞻设置(空移和控制器前瞻一起使用)
        public double m_dDiserr = 2;        //参考误差系数（设置越大，拐点处轨迹误差越大，默认可输入1）
        public double m_dSplineDis = 0.1;   //样条最小线段的参考长度（设置的越小，样条拆分越细） 默认可输入0.1
        public double m_dCornerAccel = 1200; //拐弯加速度mm/s^2，例如700
        public int m_nLimitRNum = 0;
        public double[] m_dLimitRArray = { };       //非线性小圆限速
        public double[] m_dLimitRSpArray = { };  //非线性小圆限速对应速度

        //控制器端高级设置(高端控制器支持)
        public bool m_bZsmoothMode = false; //多段合一模式
        public bool m_b3FileDown = false;   //是否三次文件下载，正常是函数形式下发
        //高级功能三次文件变量
        public const int FILE3_MAX_CHAR = 40000;        //三次文件总长度
        public static StringBuilder m_Str3File = new StringBuilder(FILE3_MAX_CHAR);
        public const int Z3P_FILE_NUM = 0;                 //3次文件编号
        public int Z3P_FILE_TASK = 10;                //运行3次文件任务号
        public bool m_bStartFile3Flag = false;           //第一次加载3次文件标志

        


        #endregion

        #region 读取参数 （配置文件路径"$\\para\\ZmotionPara.ini"）
        public void ReadPara()
        {

            //获取exe所在路径
            string str = System.Environment.CurrentDirectory + "\\";
            //运动参数文件路径
            string strFile = str + "para\\ZmotionPara.ini";

            //创建文件夹
            m_File.CreateAllDirectory(strFile);

            //各轴轴号
            m_nAxis_X = m_File.GetPrivateProfileInt("AxisNum", "X", 0, strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "X", m_nAxis_X.ToString(), strFile);

            m_nAxis_Y = m_File.GetPrivateProfileInt("AxisNum", "Y", 1, strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "Y", m_nAxis_Y.ToString(), strFile);

            m_nAxis_Z = m_File.GetPrivateProfileInt("AxisNum", "Z", 2, strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "Z", m_nAxis_Z.ToString(), strFile);

            m_nAxis_U = m_File.GetPrivateProfileInt("AxisNum", "U", 3, strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "U", m_nAxis_U.ToString(), strFile);

            //一圈脉冲数
            m_nAxis_X_OnePul = m_File.GetPrivateProfileInt("OnePul", "X", 10000, strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "X", m_nAxis_X_OnePul.ToString(), strFile);

            m_nAxis_Y_OnePul = m_File.GetPrivateProfileInt("OnePul", "Y", 10000, strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "Y", m_nAxis_Y_OnePul.ToString(), strFile);

            m_nAxis_Z_OnePul = m_File.GetPrivateProfileInt("OnePul", "Z", 10000, strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "Z", m_nAxis_Y_OnePul.ToString(), strFile);

            m_nAxis_Z_OnePul = m_File.GetPrivateProfileInt("OnePul", "U", 36000, strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "U", m_nAxis_Y_OnePul.ToString(), strFile);

            //减速比
            m_dAxis_X_Ratio = m_File.GetPrivateProfileDouble("Ratio", "X", 1, strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "X", m_dAxis_X_Ratio.ToString(), strFile);

            m_dAxis_Y_Ratio = m_File.GetPrivateProfileDouble("Ratio", "Y", 1, strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "Y", m_dAxis_Y_Ratio.ToString(), strFile);

            m_dAxis_Z_Ratio = m_File.GetPrivateProfileDouble("Ratio", "Z", 1, strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "Z", m_dAxis_Z_Ratio.ToString(), strFile);

            m_dAxis_U_Ratio = m_File.GetPrivateProfileDouble("Ratio", "U", 1, strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "U", m_dAxis_U_Ratio.ToString(), strFile);

            //导程
            m_dAxis_X_Lead = m_File.GetPrivateProfileDouble("Lead", "X", 10, strFile);
            m_File.WritePrivateProfileStringEx("Lead", "X", m_dAxis_X_Lead.ToString(), strFile);

            m_dAxis_Y_Lead = m_File.GetPrivateProfileDouble("Lead", "Y", 10, strFile);
            m_File.WritePrivateProfileStringEx("Lead", "Y", m_dAxis_Y_Lead.ToString(), strFile);

            m_dAxis_Z_Lead = m_File.GetPrivateProfileDouble("Lead", "Z", 10, strFile);
            m_File.WritePrivateProfileStringEx("Lead", "Z", m_dAxis_Z_Lead.ToString(), strFile);

            m_dAxis_U_Lead = m_File.GetPrivateProfileDouble("Lead", "U", 360, strFile);
            m_File.WritePrivateProfileStringEx("Lead", "U", m_dAxis_U_Lead.ToString(), strFile);

            //轴运动速度,加速度,减速度
            m_dAxis_X_HighSpeed = m_File.GetPrivateProfileDouble("HighSpeed", "X", 500, strFile);
            m_File.WritePrivateProfileStringEx("HighSpeed", "X", m_dAxis_X_HighSpeed.ToString(), strFile);
            m_dAxis_X_NormalSpeed = m_File.GetPrivateProfileDouble("NormalSpeed", "X", 100, strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "X", m_dAxis_X_NormalSpeed.ToString(), strFile);
            m_dAxis_X_LowSpeed = m_File.GetPrivateProfileDouble("LowSpeed", "X", 10, strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "X", m_dAxis_X_LowSpeed.ToString(), strFile);
            m_dAxis_X_Acc = m_File.GetPrivateProfileDouble("Acc", "X", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Acc", "X", m_dAxis_X_Acc.ToString(), strFile);
            m_dAxis_X_Dec = m_File.GetPrivateProfileDouble("Dec", "X", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Dec", "X", m_dAxis_X_Dec.ToString(), strFile);


            m_dAxis_Y_HighSpeed = m_File.GetPrivateProfileDouble("HighSpeed", "Y", 500, strFile);
            m_File.WritePrivateProfileStringEx("HighSpeed", "Y", m_dAxis_Y_HighSpeed.ToString(), strFile);
            m_dAxis_Y_NormalSpeed = m_File.GetPrivateProfileDouble("NormalSpeed", "Y", 100, strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "Y", m_dAxis_Y_NormalSpeed.ToString(), strFile);
            m_dAxis_Y_LowSpeed = m_File.GetPrivateProfileDouble("LowSpeed", "Y", 10, strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "Y", m_dAxis_Y_LowSpeed.ToString(), strFile);
            m_dAxis_Y_Acc = m_File.GetPrivateProfileDouble("Acc", "Y", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Acc", "Y", m_dAxis_Y_Acc.ToString(), strFile);
            m_dAxis_Y_Dec = m_File.GetPrivateProfileDouble("Dec", "Y", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Dec", "Y", m_dAxis_Y_Dec.ToString(), strFile);


            m_dAxis_Z_HighSpeed = m_File.GetPrivateProfileDouble("HighSpeed", "Z", 500, strFile);
            m_File.WritePrivateProfileStringEx("HighSpeed", "Z", m_dAxis_Z_HighSpeed.ToString(), strFile);
            m_dAxis_Z_NormalSpeed = m_File.GetPrivateProfileDouble("NormalSpeed", "Z", 100, strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "Z", m_dAxis_Z_NormalSpeed.ToString(), strFile);
            m_dAxis_Z_LowSpeed = m_File.GetPrivateProfileDouble("LowSpeed", "Z", 10, strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "Z", m_dAxis_Z_LowSpeed.ToString(), strFile);
            m_dAxis_Z_Acc = m_File.GetPrivateProfileDouble("Acc", "Z", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Acc", "Z", m_dAxis_Z_Acc.ToString(), strFile);
            m_dAxis_Z_Dec = m_File.GetPrivateProfileDouble("Dec", "Z", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Dec", "Z", m_dAxis_Z_Dec.ToString(), strFile);


            m_dAxis_U_HighSpeed = m_File.GetPrivateProfileDouble("HighSpeed", "U", 500, strFile);
            m_File.WritePrivateProfileStringEx("HighSpeed", "U", m_dAxis_U_HighSpeed.ToString(), strFile);
            m_dAxis_U_NormalSpeed = m_File.GetPrivateProfileDouble("NormalSpeed", "U", 100, strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "U", m_dAxis_U_NormalSpeed.ToString(), strFile);
            m_dAxis_U_LowSpeed = m_File.GetPrivateProfileDouble("LowSpeed", "U", 10, strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "U", m_dAxis_U_LowSpeed.ToString(), strFile);
            m_dAxis_U_Acc = m_File.GetPrivateProfileDouble("Acc", "U", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Acc", "U", m_dAxis_U_Acc.ToString(), strFile);
            m_dAxis_U_Dec = m_File.GetPrivateProfileDouble("Dec", "U", 1000, strFile);
            m_File.WritePrivateProfileStringEx("Dec", "U", m_dAxis_U_Dec.ToString(), strFile);

            //加减速时间,加减速过程S曲线设置0-250毫秒，设置后加减速过程会延长相应的时间
            m_nAxis_X_Sramp = m_File.GetPrivateProfileInt("Sramp", "X", 100, strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "X", m_nAxis_X_Sramp.ToString(), strFile);

            m_nAxis_Y_Sramp = m_File.GetPrivateProfileInt("Sramp", "Y", 100, strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "Y", m_nAxis_Y_Sramp.ToString(), strFile);

            m_nAxis_Z_Sramp = m_File.GetPrivateProfileInt("Sramp", "Z", 100, strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "Z", m_nAxis_Z_Sramp.ToString(), strFile);

            m_nAxis_U_Sramp = m_File.GetPrivateProfileInt("Sramp", "U", 100, strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "U", m_nAxis_U_Sramp.ToString(), strFile);

            //软限位,设置比较大的值代表取消软限位
            m_dAxis_X_Fs = m_File.GetPrivateProfileDouble("FsLimit", "X", 2000000, strFile);
            m_File.WritePrivateProfileStringEx("FsLimit", "X", m_dAxis_X_Fs.ToString(), strFile);
            m_dAxis_X_Rs = m_File.GetPrivateProfileDouble("RsLimit", "X", -2000000, strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "X", m_dAxis_X_Rs.ToString(), strFile);

            m_dAxis_Y_Fs = m_File.GetPrivateProfileDouble("FsLimit", "Y", 2000000, strFile);
            m_File.WritePrivateProfileStringEx("FsLimit", "Y", m_dAxis_Y_Fs.ToString(), strFile);
            m_dAxis_Y_Rs = m_File.GetPrivateProfileDouble("RsLimit", "Y", -2000000, strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "Y", m_dAxis_Y_Rs.ToString(), strFile);

            m_dAxis_Z_Fs = m_File.GetPrivateProfileDouble("FsLimit", "Z", 2000000, strFile);
            m_File.WritePrivateProfileStringEx("FsLimit", "Z", m_dAxis_Z_Fs.ToString(), strFile);
            m_dAxis_Z_Rs = m_File.GetPrivateProfileDouble("RsLimit", "Z", -2000000, strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "Z", m_dAxis_Z_Rs.ToString(), strFile);

            m_dAxis_U_Fs = m_File.GetPrivateProfileDouble("FsLimit", "U", 2000000, strFile);
            m_File.WritePrivateProfileStringEx("FsLimit", "U", m_dAxis_U_Fs.ToString(), strFile);
            m_dAxis_U_Rs = m_File.GetPrivateProfileDouble("RsLimit", "U", -2000000, strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "U", m_dAxis_U_Rs.ToString(), strFile);

            //原点正负硬限位,绑定对应in口，-1代表未绑定
            m_nAxis_X_DatumIn = m_File.GetPrivateProfileInt("DatumIn", "X", -1, strFile);
            m_File.WritePrivateProfileStringEx("DatumIn", "X", m_nAxis_X_DatumIn.ToString(), strFile);
            m_nAxis_X_FwdIn = m_File.GetPrivateProfileInt("FwdIn", "X", -1, strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "X", m_nAxis_X_FwdIn.ToString(), strFile);
            m_nAxis_X_RevIn = m_File.GetPrivateProfileInt("RevIn", "X", -1, strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "X", m_nAxis_X_RevIn.ToString(), strFile);

            m_nAxis_Y_DatumIn = m_File.GetPrivateProfileInt("DatumIn", "Y", -1, strFile);
            m_File.WritePrivateProfileStringEx("DatumIn", "Y", m_nAxis_Y_DatumIn.ToString(), strFile);
            m_nAxis_Y_FwdIn = m_File.GetPrivateProfileInt("FwdIn", "Y", -1, strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "Y", m_nAxis_Y_FwdIn.ToString(), strFile);
            m_nAxis_Y_RevIn = m_File.GetPrivateProfileInt("RevIn", "Y", -1, strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "Y", m_nAxis_Y_RevIn.ToString(), strFile);

            m_nAxis_Z_DatumIn = m_File.GetPrivateProfileInt("DatumIn", "Z", -1, strFile);
            m_File.WritePrivateProfileStringEx("DatumIn", "Z", m_nAxis_Z_DatumIn.ToString(), strFile);
            m_nAxis_Z_FwdIn = m_File.GetPrivateProfileInt("FwdIn", "Z", -1, strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "Z", m_nAxis_Z_FwdIn.ToString(), strFile);
            m_nAxis_Z_RevIn = m_File.GetPrivateProfileInt("RevIn", "Z", -1, strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "Z", m_nAxis_Z_RevIn.ToString(), strFile);

            m_nAxis_U_DatumIn = m_File.GetPrivateProfileInt("DatumIn", "U", -1, strFile);
            m_File.WritePrivateProfileStringEx("DatumIn", "U", m_nAxis_U_DatumIn.ToString(), strFile);
            m_nAxis_U_FwdIn = m_File.GetPrivateProfileInt("FwdIn", "U", -1, strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "U", m_nAxis_U_FwdIn.ToString(), strFile);
            m_nAxis_U_RevIn = m_File.GetPrivateProfileInt("RevIn", "U", -1, strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "U", m_nAxis_U_RevIn.ToString(), strFile);

            //快减减速度,急停和异常时候减速度
            m_dAxis_X_FastDec = m_File.GetPrivateProfileDouble("FastDec", "X", 10000, strFile);
            m_File.WritePrivateProfileStringEx("FastDec", "X", m_dAxis_X_FastDec.ToString(), strFile);

            m_dAxis_Y_FastDec = m_File.GetPrivateProfileDouble("FastDec", "Y", 10000, strFile);
            m_File.WritePrivateProfileStringEx("FastDec", "Y", m_dAxis_Y_FastDec.ToString(), strFile);

            m_dAxis_Z_FastDec = m_File.GetPrivateProfileDouble("FastDec", "Z", 10000, strFile);
            m_File.WritePrivateProfileStringEx("FastDec", "Z", m_dAxis_Z_FastDec.ToString(), strFile);

            m_dAxis_U_FastDec = m_File.GetPrivateProfileDouble("FastDec", "U", 10000, strFile);
            m_File.WritePrivateProfileStringEx("FastDec", "U", m_dAxis_U_FastDec.ToString(), strFile);

            //回原方式和回原偏移
            m_bAxis_X_BusDatum = m_File.GetPrivateProfileBool("IfBusDatum", "X", false, strFile);
            m_File.WritePrivateProfileStringEx("IfBusDatum", "X", m_bAxis_X_BusDatum.ToString(), strFile);
            m_nAxis_X_DatumType = m_File.GetPrivateProfileInt("DatumType", "X", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "X", m_nAxis_X_DatumType.ToString(), strFile);
            m_dAxis_X_DatumOffset = m_File.GetPrivateProfileDouble("DatumOffset", "X", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "X", m_dAxis_X_DatumOffset.ToString(), strFile);
            m_dAxis_X_DatumSpeed = m_File.GetPrivateProfileDouble("DatumSpeed", "X", 10, strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "X", m_dAxis_X_DatumSpeed.ToString(), strFile);
            m_dAxis_X_Creep = m_File.GetPrivateProfileDouble("Creep", "X", 2, strFile);
            m_File.WritePrivateProfileStringEx("Creep", "X", m_dAxis_X_Creep.ToString(), strFile);

            m_bAxis_Y_BusDatum = m_File.GetPrivateProfileBool("IfBusDatum", "Y", false, strFile);
            m_File.WritePrivateProfileStringEx("IfBusDatum", "Y", m_bAxis_Y_BusDatum.ToString(), strFile);
            m_nAxis_Y_DatumType = m_File.GetPrivateProfileInt("DatumType", "Y", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "Y", m_nAxis_Y_DatumType.ToString(), strFile);
            m_dAxis_Y_DatumOffset = m_File.GetPrivateProfileDouble("DatumOffset", "Y", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "Y", m_dAxis_Y_DatumOffset.ToString(), strFile);
            m_dAxis_Y_DatumSpeed = m_File.GetPrivateProfileDouble("DatumSpeed", "Y", 10, strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "Y", m_dAxis_Y_DatumSpeed.ToString(), strFile);
            m_dAxis_Y_Creep = m_File.GetPrivateProfileDouble("Creep", "Y", 2, strFile);
            m_File.WritePrivateProfileStringEx("Creep", "Y", m_dAxis_Y_Creep.ToString(), strFile);

            m_bAxis_Z_BusDatum = m_File.GetPrivateProfileBool("IfBusDatum", "Z", false, strFile);
            m_File.WritePrivateProfileStringEx("IfBusDatum", "Z", m_bAxis_Z_BusDatum.ToString(), strFile);
            m_nAxis_Z_DatumType = m_File.GetPrivateProfileInt("DatumType", "Z", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "Z", m_nAxis_Z_DatumType.ToString(), strFile);
            m_dAxis_Z_DatumOffset = m_File.GetPrivateProfileDouble("DatumOffset", "Z", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "Z", m_dAxis_Z_DatumOffset.ToString(), strFile);
            m_dAxis_Z_DatumSpeed = m_File.GetPrivateProfileDouble("DatumSpeed", "Z", 10, strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "Z", m_dAxis_Z_DatumSpeed.ToString(), strFile);
            m_dAxis_Z_Creep = m_File.GetPrivateProfileDouble("Creep", "Z", 2, strFile);
            m_File.WritePrivateProfileStringEx("Creep", "Z", m_dAxis_Z_Creep.ToString(), strFile);

            m_bAxis_U_BusDatum = m_File.GetPrivateProfileBool("IfBusDatum", "U", false, strFile);
            m_File.WritePrivateProfileStringEx("IfBusDatum", "U", m_bAxis_U_BusDatum.ToString(), strFile);
            m_nAxis_U_DatumType = m_File.GetPrivateProfileInt("DatumType", "U", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "U", m_nAxis_U_DatumType.ToString(), strFile);
            m_dAxis_U_DatumOffset = m_File.GetPrivateProfileDouble("DatumOffset", "U", 0, strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "U", m_dAxis_U_DatumOffset.ToString(), strFile);
            m_dAxis_U_DatumSpeed = m_File.GetPrivateProfileDouble("DatumSpeed", "U", 10, strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "U", m_dAxis_U_DatumSpeed.ToString(), strFile);
            m_dAxis_U_Creep = m_File.GetPrivateProfileDouble("Creep", "U", 2, strFile);
            m_File.WritePrivateProfileStringEx("Creep", "U", m_dAxis_U_Creep.ToString(), strFile);

            //空移参数
            m_fCMoveSpeed = (float)m_File.GetPrivateProfileDouble("空移", "速度", 1500, strFile);
            m_File.WritePrivateProfileStringEx("空移", "速度", m_fCMoveSpeed.ToString(), strFile);

            m_fCMoveAccel = (float)m_File.GetPrivateProfileDouble("空移", "加速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("空移", "加速度", m_fCMoveAccel.ToString(), strFile);

            m_fCMoveDecel = (float)m_File.GetPrivateProfileDouble("空移", "减速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("空移", "减速度", m_fCMoveDecel.ToString(), strFile);

            m_fCMoveSramp = (float)m_File.GetPrivateProfileDouble("空移", "SRAMP", 100, strFile);
            m_File.WritePrivateProfileStringEx("空移", "SRAMP", m_fCMoveSramp.ToString(), strFile);

            m_fCMoveJerk = (float)m_File.GetPrivateProfileDouble("空移", "JERK", 0, strFile);
            m_File.WritePrivateProfileStringEx("空移", "JERK", m_fCMoveJerk.ToString(), strFile);

            //加工参数
            m_fXYSpeed = (float)m_File.GetPrivateProfileDouble("加工", "速度", 1500, strFile);
            m_File.WritePrivateProfileStringEx("加工", "速度", m_fXYSpeed.ToString(), strFile);

            m_fXYAccel = (float)m_File.GetPrivateProfileDouble("加工", "加速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("加工", "加速度", m_fXYAccel.ToString(), strFile);

            m_fXYDecel = (float)m_File.GetPrivateProfileDouble("加工", "减速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("加工", "减速度", m_fXYDecel.ToString(), strFile);

            m_fXYSramp = (float)m_File.GetPrivateProfileDouble("加工", "SRAMP", 100, strFile);
            m_File.WritePrivateProfileStringEx("加工", "SRAMP", m_fXYSramp.ToString(), strFile);

            m_fXYJerk = (float)m_File.GetPrivateProfileDouble("加工", "JERK", 0, strFile);
            m_File.WritePrivateProfileStringEx("加工", "JERK", m_fXYJerk.ToString(), strFile);

            //抬落刀
            m_fZSpeed = (float)m_File.GetPrivateProfileDouble("抬落刀", "速度", 1500, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "速度", m_fZSpeed.ToString(), strFile);

            m_fZAccel = (float)m_File.GetPrivateProfileDouble("抬落刀", "加速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "加速度", m_fZAccel.ToString(), strFile);

            m_fZDecel = (float)m_File.GetPrivateProfileDouble("抬落刀", "减速度", 15000, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "减速度", m_fZDecel.ToString(), strFile);

            m_fZSramp = (float)m_File.GetPrivateProfileDouble("抬落刀", "SRAMP", 100, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "SRAMP", m_fZSramp.ToString(), strFile);

            m_fZJerk = (float)m_File.GetPrivateProfileDouble("抬落刀", "JERK", 0, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "JERK", m_fZJerk.ToString(), strFile);

            m_fZSafePos = (float)m_File.GetPrivateProfileDouble("抬落刀", "SafePos", 0, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "SafePos", m_fZSafePos.ToString(), strFile);

            m_fZDownPos = (float)m_File.GetPrivateProfileDouble("抬落刀", "DownPos", 0, strFile);
            m_File.WritePrivateProfileStringEx("抬落刀", "DownPos", m_fZDownPos.ToString(), strFile);
            //控制器前瞻设置
            m_nCornerMode = m_File.GetPrivateProfileInt("控制器前瞻参数", "Corner_Mode", 0, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Corner_Mode", m_nCornerMode.ToString(), strFile);

            m_fDecelAngle = (float)m_File.GetPrivateProfileDouble("控制器前瞻参数", "Decel_Angle", 30, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Decel_Angle", m_fDecelAngle.ToString(), strFile);

            m_fStopAngle = (float)m_File.GetPrivateProfileDouble("控制器前瞻参数", "Stop_Angle", 30, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Stop_Angle", m_fStopAngle.ToString(), strFile);

            m_fZsmooth = (float)m_File.GetPrivateProfileDouble("控制器前瞻参数", "Zsmooth", 2, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Zsmooth", m_fZsmooth.ToString(), strFile);

            m_fLimitR = (float)m_File.GetPrivateProfileDouble("控制器前瞻参数", "LimitR", 200, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "LimitR", m_fLimitR.ToString(), strFile);

            m_fLimitRMinSp = (float)m_File.GetPrivateProfileDouble("控制器前瞻参数", "LimitRMinSp", 120, strFile);
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "LimitRMinSp", m_fLimitRMinSp.ToString(), strFile);

            //函数前瞻设置
            m_dDiserr = m_File.GetPrivateProfileDouble("函数前瞻设置", "Diserr", 2, strFile);
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "Diserr", m_dDiserr.ToString(), strFile);

            m_dSplineDis = m_File.GetPrivateProfileDouble("函数前瞻设置", "SplineDis", 0.1, strFile);
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "SplineDis", m_dSplineDis.ToString(), strFile);

            m_dCornerAccel = m_File.GetPrivateProfileDouble("函数前瞻设置", "CornerAccel", 12000, strFile);
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "CornerAccel", m_dCornerAccel.ToString(), strFile);

            m_nLimitRNum = m_File.GetPrivateProfileInt("函数前瞻设置", "LimitRNum", 0, strFile);
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "LimitRNum", m_nLimitRNum.ToString(), strFile);

            double[] LimitRArray = new double[m_nLimitRNum];
            double[] LimitRSpArray = new double[m_nLimitRNum];

            for (int i = 0; i < m_nLimitRNum; i++)
            {
                LimitRArray[i] = m_File.GetPrivateProfileDouble("函数前瞻设置", $"LimitRArray[{i}]", 0, strFile);
                m_File.WritePrivateProfileStringEx("函数前瞻设置", $"LimitRArray[{i}]", LimitRArray[i].ToString(), strFile);

                LimitRSpArray[i] = m_File.GetPrivateProfileDouble("函数前瞻设置", $"LimitRSpArray[{i}]", 0, strFile);
                m_File.WritePrivateProfileStringEx("函数前瞻设置", $"LimitRSpArray[{i}]", LimitRSpArray[i].ToString(), strFile);
            }
            m_dLimitRArray = LimitRArray;
            m_dLimitRSpArray = LimitRSpArray;

            //控制器端高级设置(高端控制器支持)
            m_bZsmoothMode = m_File.GetPrivateProfileBool("高级设置", "ZsmoothMode", false, strFile);
            m_File.WritePrivateProfileStringEx("高级设置", "ZsmoothMode", m_bZsmoothMode.ToString(), strFile);

            m_b3FileDown = m_File.GetPrivateProfileBool("高级设置", "3FileDown", false, strFile);
            m_File.WritePrivateProfileStringEx("高级设置", "3FileDown", m_b3FileDown.ToString(), strFile);
        }
        #endregion

        #region 保存参数 （配置文件路径"$\\para\\ZmotionPara.ini"）
        public void WritePara()
        {

            //获取exe所在路径
            string str = System.Environment.CurrentDirectory + "\\";
            //运动参数文件路径
            string strFile = str + "para\\ZmotionPara.ini";

            //创建文件夹
            m_File.CreateAllDirectory(strFile);

            //各轴轴号
            m_File.WritePrivateProfileStringEx("AxisNum", "X", m_nAxis_X.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "Y", m_nAxis_Y.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "Z", m_nAxis_Z.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("AxisNum", "U", m_nAxis_U.ToString(), strFile);

            //一圈脉冲数
            m_File.WritePrivateProfileStringEx("OnePul", "X", m_nAxis_X_OnePul.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "Y", m_nAxis_Y_OnePul.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "Z", m_nAxis_Y_OnePul.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("OnePul", "U", m_nAxis_Y_OnePul.ToString(), strFile);

            //减速比
            m_File.WritePrivateProfileStringEx("Ratio", "X", m_dAxis_X_Ratio.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "Y", m_dAxis_Y_Ratio.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "Z", m_dAxis_Z_Ratio.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Ratio", "U", m_dAxis_U_Ratio.ToString(), strFile);

            //导程
            m_File.WritePrivateProfileStringEx("Lead", "X", m_dAxis_X_Lead.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Lead", "Y", m_dAxis_Y_Lead.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Lead", "Z", m_dAxis_Z_Lead.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Lead", "U", m_dAxis_U_Lead.ToString(), strFile);

            //轴运动速度,加速度,减速度
            m_File.WritePrivateProfileStringEx("HighSpeed", "X", m_dAxis_X_HighSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "X", m_dAxis_X_NormalSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "X", m_dAxis_X_LowSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Acc", "X", m_dAxis_X_Acc.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Dec", "X", m_dAxis_X_Dec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("HighSpeed", "Y", m_dAxis_Y_HighSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "Y", m_dAxis_Y_NormalSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "Y", m_dAxis_Y_LowSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Acc", "Y", m_dAxis_Y_Acc.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Dec", "Y", m_dAxis_Y_Dec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("HighSpeed", "Z", m_dAxis_Z_HighSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "Z", m_dAxis_Z_NormalSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "Z", m_dAxis_Z_LowSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Acc", "Z", m_dAxis_Z_Acc.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Dec", "Z", m_dAxis_Z_Dec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("HighSpeed", "U", m_dAxis_U_HighSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("NormalSpeed", "U", m_dAxis_U_NormalSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("LowSpeed", "U", m_dAxis_U_LowSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Acc", "U", m_dAxis_U_Acc.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Dec", "U", m_dAxis_U_Dec.ToString(), strFile);
            //加减速时间,加减速过程S曲线设置0-250毫秒，设置后加减速过程会延长相应的时间
            m_File.WritePrivateProfileStringEx("Sramp", "X", m_nAxis_X_Sramp.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "Y", m_nAxis_Y_Sramp.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "Z", m_nAxis_Z_Sramp.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Sramp", "U", m_nAxis_U_Sramp.ToString(), strFile);

            //软限位,设置比较大的值代表取消软限位
            m_File.WritePrivateProfileStringEx("FsLimit", "X", m_dAxis_X_Fs.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "X", m_dAxis_X_Rs.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FsLimit", "Y", m_dAxis_Y_Fs.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "Y", m_dAxis_Y_Rs.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FsLimit", "Z", m_dAxis_Z_Fs.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "Z", m_dAxis_Z_Rs.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FsLimit", "U", m_dAxis_U_Fs.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RsLimit", "U", m_dAxis_U_Rs.ToString(), strFile);
            //原点正负硬限位,绑定对应in口，-1代表未绑定
            m_File.WritePrivateProfileStringEx("DatumIn", "X", m_nAxis_X_DatumIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "X", m_nAxis_X_FwdIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "X", m_nAxis_X_RevIn.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("DatumIn", "Y", m_nAxis_Y_DatumIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "Y", m_nAxis_Y_FwdIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "Y", m_nAxis_Y_RevIn.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("DatumIn", "Z", m_nAxis_Z_DatumIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "Z", m_nAxis_Z_FwdIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "Z", m_nAxis_Z_RevIn.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("DatumIn", "U", m_nAxis_U_DatumIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("FwdIn", "U", m_nAxis_U_FwdIn.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("RevIn", "U", m_nAxis_U_RevIn.ToString(), strFile);

            //快减减速度,急停和异常时候减速度
            m_File.WritePrivateProfileStringEx("FastDec", "X", m_dAxis_X_FastDec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FastDec", "Y", m_dAxis_Y_FastDec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FastDec", "Z", m_dAxis_Z_FastDec.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("FastDec", "U", m_dAxis_U_FastDec.ToString(), strFile);

            //回原方式和回原偏移
            m_File.WritePrivateProfileStringEx("IfBusDatum", "X", m_bAxis_X_BusDatum.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "X", m_nAxis_X_DatumType.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "X", m_dAxis_X_DatumOffset.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "X", m_dAxis_X_DatumSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Creep", "X", m_dAxis_X_Creep.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("IfBusDatum", "Y", m_bAxis_Y_BusDatum.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "Y", m_nAxis_Y_DatumType.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "Y", m_dAxis_Y_DatumOffset.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "Y", m_dAxis_Y_DatumSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Creep", "Y", m_dAxis_Y_Creep.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("IfBusDatum", "Z", m_bAxis_Z_BusDatum.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "Z", m_nAxis_Z_DatumType.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "Z", m_dAxis_Z_DatumOffset.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "Z", m_dAxis_Z_DatumSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Creep", "Z", m_dAxis_Z_Creep.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("IfBusDatum", "U", m_bAxis_U_BusDatum.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumType", "U", m_nAxis_U_DatumType.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumOffset", "U", m_dAxis_U_DatumOffset.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("DatumSpeed", "U", m_dAxis_U_DatumSpeed.ToString(), strFile);
            m_File.WritePrivateProfileStringEx("Creep", "U", m_dAxis_U_Creep.ToString(), strFile);

            //空移参数
            m_File.WritePrivateProfileStringEx("空移", "速度", m_fCMoveSpeed.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("空移", "加速度", m_fCMoveAccel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("空移", "减速度", m_fCMoveDecel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("空移", "SRAMP", m_fCMoveSramp.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("空移", "JERK", m_fCMoveJerk.ToString(), strFile);

            //加工参数
            m_File.WritePrivateProfileStringEx("加工", "速度", m_fXYSpeed.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("加工", "加速度", m_fXYAccel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("加工", "减速度", m_fXYDecel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("加工", "SRAMP", m_fXYSramp.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("加工", "JERK", m_fXYJerk.ToString(), strFile);

            //抬落刀
            m_File.WritePrivateProfileStringEx("抬落刀", "速度", m_fZSpeed.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("抬落刀", "加速度", m_fZAccel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("抬落刀", "减速度", m_fZDecel.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("抬落刀", "SRAMP", m_fZSramp.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("抬落刀", "JERK", m_fZJerk.ToString(), strFile);
 
            m_File.WritePrivateProfileStringEx("抬落刀", "SafePos", m_fZSafePos.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("抬落刀", "DownPos", m_fZDownPos.ToString(), strFile);

            //控制器前瞻设置
            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Corner_Mode", m_nCornerMode.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Decel_Angle", m_fDecelAngle.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Stop_Angle", m_fStopAngle.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "Zsmooth", m_fZsmooth.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "LimitR", m_fLimitR.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("控制器前瞻参数", "LimitRMinSp", m_fLimitRMinSp.ToString(), strFile);

            //函数前瞻设置
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "Diserr", m_dDiserr.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("函数前瞻设置", "SplineDis", m_dSplineDis.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("函数前瞻设置", "CornerAccel", m_dCornerAccel.ToString(), strFile);

            m_nLimitRNum = m_dLimitRArray.Length;
            m_File.WritePrivateProfileStringEx("函数前瞻设置", "LimitRNum", m_nLimitRNum.ToString(), strFile);

            for (int i = 0; i < m_nLimitRNum; i++)
            {
                m_File.WritePrivateProfileStringEx("函数前瞻设置", $"LimitRArray[{i}]", m_dLimitRArray[i].ToString(), strFile);

                m_File.WritePrivateProfileStringEx("函数前瞻设置", $"LimitRSpArray[{i}]", m_dLimitRSpArray[i].ToString(), strFile);
            }


            //控制器端高级设置(高端控制器支持)
            m_File.WritePrivateProfileStringEx("高级设置", "ZsmoothMode", m_bZsmoothMode.ToString(), strFile);

            m_File.WritePrivateProfileStringEx("高级设置", "3FileDown", m_b3FileDown.ToString(), strFile);
        }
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

        #region 初始化运动控制控卡
        public bool ZmcCardIni(string strIpAddress)
        {
            //读取运动控制参数
            ReadPara();
            int iret = 0;
            //打开运动控制器(ip"192.168.0.11" 正运动控制卡 ; ip"127.0.0.1" 正运动仿真器)      
            iret += zmcaux.ZAux_OpenEth(strIpAddress, out g_handle); CommandHandler("ZAux_OpenEth", iret);

            //设置初始轴参数
            iret += AxisParaSet();
            //返回结果：如果运动控制指令返回值为0，初始化成功
            return iret == 0 ? m_bInited = true : m_bInited = false;
        }
        #endregion

        #region 设置轴参数
        public int AxisParaSet()
        {
            int iret = 0;
            int[] axisnum = { m_nAxis_X, m_nAxis_Y, m_nAxis_Z, m_nAxis_U };
            float[] units = { (float)(m_nAxis_X_OnePul * m_dAxis_X_Ratio / m_dAxis_X_Lead), (float)(m_nAxis_Y_OnePul * m_dAxis_Y_Ratio / m_dAxis_Y_Lead), (float)(m_nAxis_Z_OnePul * m_dAxis_Z_Ratio / m_dAxis_Z_Lead), (float)(m_nAxis_U_OnePul * m_dAxis_U_Ratio / m_dAxis_U_Lead) };     //脉冲当量,单位pulse
            float[] speed = { (float)m_dAxis_X_NormalSpeed, (float)m_dAxis_Y_NormalSpeed, (float)m_dAxis_Z_NormalSpeed, (float)m_dAxis_U_NormalSpeed };  //初始速度,units/s
            float[] accel = { (float)m_dAxis_X_Acc, (float)m_dAxis_Y_Acc, (float)m_dAxis_Z_Acc, (float)m_dAxis_U_Acc }; //初始加速度,units/s2
            float[] decel = { (float)m_dAxis_X_Dec, (float)m_dAxis_Y_Acc, (float)m_dAxis_Z_Acc, (float)m_dAxis_U_Acc }; //初始减速度,units/s2
            float[] sramp = { m_nAxis_X_Sramp, m_nAxis_Y_Sramp, m_nAxis_Z_Sramp, m_nAxis_U_Sramp }; //加减速时间
            float[] fslimit = { (float)m_dAxis_X_Fs, (float)m_dAxis_Y_Fs, (float)m_dAxis_Z_Fs, (float)m_dAxis_U_Fs };   //正软限位
            float[] rslimit = { (float)m_dAxis_X_Rs, (float)m_dAxis_Y_Rs, (float)m_dAxis_Z_Rs, (float)m_dAxis_U_Rs };    //负软限位
            int[] datumin = { m_nAxis_X_DatumIn, m_nAxis_Y_DatumIn, m_nAxis_Z_DatumIn, m_nAxis_U_DatumIn }; //原点in
            int[] fwdin = { m_nAxis_X_FwdIn, m_nAxis_Y_FwdIn, m_nAxis_Z_FwdIn, m_nAxis_U_FwdIn };       //正限位in
            int[] revin = { m_nAxis_X_RevIn, m_nAxis_Y_RevIn, m_nAxis_Z_RevIn, m_nAxis_U_RevIn };   //负限位in
            float[] fastdec = { (float)m_dAxis_X_FastDec, (float)m_dAxis_Y_FastDec, (float)m_dAxis_Z_FastDec, (float)m_dAxis_U_FastDec }; //初始急停减速度,units/s2
            float[] creep = { (float)m_dAxis_X_Creep, (float)m_dAxis_Y_Creep, (float)m_dAxis_Z_Creep, (float)m_dAxis_U_Creep };                   //初始回原爬行速度,units/s

            //若句柄g_handle为0说明链接控制卡失败,返回值sRtn为非0错误码。
            if (g_handle != (IntPtr)0)
            {
                for (int i = 0; i < m_AxisNum; i++)
                {
                    //设置各轴的运动参数
                    iret += zmcaux.ZAux_Direct_SetUnits(g_handle, axisnum[i], units[i]); CommandHandler("ZAux_Direct_SetUnits", iret);
                    iret += zmcaux.ZAux_Direct_SetSpeed(g_handle, axisnum[i], speed[i]); CommandHandler("ZAux_Direct_SetSpeed", iret);
                    iret += zmcaux.ZAux_Direct_SetAccel(g_handle, axisnum[i], accel[i]); CommandHandler("ZAux_Direct_SetAccel", iret);
                    iret += zmcaux.ZAux_Direct_SetDecel(g_handle, axisnum[i], decel[i]); CommandHandler("ZAux_Direct_SetDecel", iret);
                    iret += zmcaux.ZAux_Direct_SetSramp(g_handle, axisnum[i], sramp[i]); CommandHandler("ZAux_Direct_SetSramp", iret);
                    iret += zmcaux.ZAux_Direct_SetFastDec(g_handle, axisnum[i], fastdec[i]); CommandHandler("ZAux_Direct_SetFastDec", iret);

                    //设置各轴的正限位、负限位、原点、报警信号 所对应的输入口
                    iret += zmcaux.ZAux_Direct_SetFsLimit(g_handle, axisnum[i], fslimit[i]); CommandHandler("ZAux_Direct_SetFsLimit", iret);
                    iret += zmcaux.ZAux_Direct_SetRsLimit(g_handle, axisnum[i], rslimit[i]); CommandHandler("ZAux_Direct_SetRsLimit", iret);
                    iret += zmcaux.ZAux_Direct_SetFwdIn(g_handle, axisnum[i], fwdin[i]); CommandHandler("ZAux_Direct_SetFwdIn", iret);
                    iret += zmcaux.ZAux_Direct_SetRevIn(g_handle, axisnum[i], revin[i]); CommandHandler("ZAux_Direct_SetRevIn", iret);
                    iret += zmcaux.ZAux_Direct_SetDatumIn(g_handle, axisnum[i], datumin[i]); CommandHandler("ZAux_Direct_SetDatumIn", iret);

                }
            }
            return iret;
        }
        #endregion

        #region 轴单独回原(下发进缓冲,程序不阻塞)
        public int AxisHome(int nAxis, int homemode, float homespeed, float homecreep, bool ifbushome, float homeoffset)
        {

            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功

            int iret = 0;
            StringBuilder cmdbuffack = new StringBuilder(2048);
            iret += zmcaux.ZAux_Direct_SetSpeed(g_handle, nAxis, homespeed); CommandHandler("ZAux_Direct_SetSpeed", iret);
            iret += zmcaux.ZAux_Direct_SetCreep(g_handle, nAxis, homecreep); CommandHandler("ZAux_Direct_SetCreep", iret);
            iret += zmcaux.ZAux_DirectCommand(g_handle, $"DATUM_OFFSET({nAxis}) = {homeoffset}", cmdbuffack, 2048); CommandHandler("ZAux_DirectCommand", iret);

            if (!ifbushome)
            {
                //控制器回零
                iret += zmcaux.ZAux_Direct_Single_Datum(g_handle, nAxis, homemode); CommandHandler("ZAux_Direct_Single_Datum", iret);
            }
            else
            {
                //驱动器回零
                iret += zmcaux.ZAux_BusCmd_Datum(g_handle, (uint)nAxis, (uint)homemode); CommandHandler("ZAux_BusCmd_Datum", iret);
            }
            return iret;
        }
        #endregion

        #region 总回原(先Z轴回原,再U轴回原,最后XY回原,程序会阻塞)
        public bool AllAxisHome()
        {
            m_bHomeed = false;
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功

            int iret = 0;
            bool ifhomeok = false;
            //Z轴回原
            iret += AxisHome(m_nAxis_Z, m_nAxis_Z_DatumType, (float)m_dAxis_Z_DatumSpeed, (float)m_dAxis_Z_Creep, m_bAxis_Z_BusDatum, (float)m_dAxis_Z_DatumOffset);
            if (!CheckAxisIdle(1, new int[] { m_nAxis_Z })) return false;
            if (!CheckHomeStatus(1, new int[] { m_nAxis_Z }, new bool[] { m_bAxis_Z_BusDatum })) return false;

            //R轴回原
            iret += AxisHome(m_nAxis_U, m_nAxis_U_DatumType, (float)m_dAxis_U_DatumSpeed, (float)m_dAxis_U_Creep, m_bAxis_U_BusDatum, (float)m_dAxis_U_DatumOffset);
            if (!CheckAxisIdle(1, new int[] { m_nAxis_U })) return false;
            if (!CheckHomeStatus(1, new int[] { m_nAxis_U }, new bool[] { m_bAxis_U_BusDatum })) return false;

            //XY一起回原
            iret += AxisHome(m_nAxis_X, m_nAxis_X_DatumType, (float)m_dAxis_X_DatumSpeed, (float)m_dAxis_X_Creep, m_bAxis_X_BusDatum, (float)m_dAxis_X_DatumOffset);
            iret += AxisHome(m_nAxis_Y, m_nAxis_Y_DatumType, (float)m_dAxis_Y_DatumSpeed, (float)m_dAxis_Y_Creep, m_bAxis_Y_BusDatum, (float)m_dAxis_Y_DatumOffset);
            if (!CheckAxisIdle(2, new int[] { m_nAxis_X, m_nAxis_Y })) return false;
            if (!CheckHomeStatus(2, new int[] { m_nAxis_X, m_nAxis_Y }, new bool[] { m_bAxis_X_BusDatum, m_bAxis_Y_BusDatum })) return false;

            if (iret != 0) return false;
            m_bHomeed = true;
            return true;
        }
        #endregion

        #region 轴持续运动(不阻塞)
        public int AxisVmove(int nAxis, bool bdir, float speed)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功

            int iret = 0;
            iret += zmcaux.ZAux_Direct_SetSpeed(g_handle, nAxis, speed); CommandHandler("ZAux_Direct_SetSpeed", iret);

            if (bdir)       //正向
            {
                iret += zmcaux.ZAux_Direct_Single_Vmove(g_handle, nAxis, 1); CommandHandler("ZAux_Direct_Single_Vmove", iret);
            }
            else       //负向
            {
                iret += zmcaux.ZAux_Direct_Single_Vmove(g_handle, nAxis, -1); CommandHandler("ZAux_Direct_Single_Vmove", iret);
            }
            return iret;
        }
        #endregion

        #region 轴相对运动(不阻塞)
        public int AxisMove(int nAxis, float speed, float dis)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功

            int iret = 0;
            iret += zmcaux.ZAux_Direct_SetSpeed(g_handle, nAxis, speed); CommandHandler("ZAux_Direct_SetSpeed", iret);
            iret += zmcaux.ZAux_Direct_Single_Move(g_handle, nAxis, dis); CommandHandler("ZAux_Direct_Single_Move", iret);

            return iret;
        }
        #endregion

        #region 轴绝对运动(不阻塞)
        public int AxisMoveAbs(int nAxis, float speed, float dis)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功

            int iret = 0;
            iret += zmcaux.ZAux_Direct_SetSpeed(g_handle, nAxis, speed); CommandHandler("ZAux_Direct_SetSpeed", iret);
            iret += zmcaux.ZAux_Direct_Single_MoveAbs(g_handle, nAxis, dis); CommandHandler("ZAux_Direct_Single_Move", iret);

            return iret;
        }
        #endregion

        #region 单轴停止(不阻塞)
        public int AxisCancel(int nAxis)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功

            int iret = 0;
            iret += zmcaux.ZAux_Direct_Single_Cancel(g_handle, nAxis, 2); CommandHandler("ZAux_Direct_Single_Cancel", iret);

            return iret;
        }
        #endregion

        #region 检测轴是否正常运动完成
        public bool CheckAxisIdle(int imaxaxises, int[] piAxislist)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            int iret = 0;
            for (int i = 0; i < imaxaxises; i++)
            {
                int idle = 0;
                while (true)
                {
                    iret = zmcaux.ZAux_Direct_GetIfIdle(g_handle, piAxislist[i], ref idle); CommandHandler("ZAux_Direct_GetIfIdle", iret);
                    if (iret != 0) return false;
                    if (idle == -1) break;
                }
            }
            return true;
        }
        #endregion

        #region 检测回零标志位
        public bool CheckHomeStatus(int imaxaxises, int[] piAxislist, bool[] ifBushomelist)
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功
            int iret = 0;
            for (int i = 0; i < imaxaxises; i++)
            {
                uint homestatus = 0;
                if (ifBushomelist[i])
                { iret += zmcaux.ZAux_BusCmd_GetHomeStatus(g_handle, (uint)piAxislist[i], ref homestatus); CommandHandler("ZAux_BusCmd_GetHomeStatus", iret); }
                else
                { iret += zmcaux.ZAux_Direct_GetHomeStatus(g_handle, piAxislist[i], ref homestatus); CommandHandler("ZAux_Direct_GetHomeStatus", iret); }
                if (iret != 0) return false;
                if (homestatus == 0) return false;
            }
            return true;
        }
        #endregion

        #region IO读写

        #endregion

        #region 控制器前瞻参数初始化
        public bool RunParaIni()
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return false;  //-1代表初始化未成功

            int iret = 0;
            //控制器前瞻参数设置到主轴上
            iret += zmcaux.ZAux_Direct_SetCornerMode(g_handle, m_nAxis_X, m_nCornerMode); CommandHandler("ZAux_Direct_SetCornerMode", iret);   //Corner_Mode
            iret += zmcaux.ZAux_Direct_SetMerge(g_handle, m_nAxis_X, 1); CommandHandler("ZAux_Direct_SetMerge", iret);       //打开连续插补
            iret += zmcaux.ZAux_Direct_SetFullSpRadius(g_handle, m_nAxis_X, m_fLimitR); CommandHandler("ZAux_Direct_SetFullSpRadius", iret);    //设置小圆限速半径
            StringBuilder cmdbuffack = new StringBuilder(2048);
            iret += zmcaux.ZAux_Execute(g_handle, "SPLIMIT_RADIUS(" + m_nAxis_X.ToString() + ") = " + m_fLimitRMinSp.ToString(), cmdbuffack, 2048);  CommandHandler("ZAux_Execute", iret);//小圆限速最小限速
            iret += zmcaux.ZAux_Direct_SetZsmooth(g_handle, m_nAxis_X, m_fZsmooth); CommandHandler("ZAux_Direct_SetZsmooth", iret); //倒角半径
            iret += zmcaux.ZAux_Direct_SetDecelAngle(g_handle, m_nAxis_X, (float)((m_fDecelAngle / 180) * Math.PI)); CommandHandler("ZAux_Direct_SetDecelAngle", iret);      //减速角
            iret += zmcaux.ZAux_Direct_SetStopAngle(g_handle, m_nAxis_X, (float)((m_fStopAngle / 180) * Math.PI)); CommandHandler("ZAux_Direct_SetStopAngle", iret);    //停止角
            iret += zmcaux.ZAux_Direct_SetStartMoveSpeed(g_handle, m_nAxis_X, m_fXYSpeed); CommandHandler("ZAux_Direct_SetStartMoveSpeed", iret);     //起始速度设置成加工速度
            iret += zmcaux.ZAux_Direct_SetEndMoveSpeed(g_handle, m_nAxis_X, m_fXYSpeed); CommandHandler("ZAux_Direct_SetEndMoveSpeed", iret);    //结束速度设置成加工速度

            if (iret != 0) return false;
            return true;
        }
        #endregion

        #region ZTrackSmooth函数平滑下发
        public int SmoothByZTrackDown(double[] originalPos,ref float StartRDpos) 
        {
            //判断控制卡是否初始化成功
            if (!m_bInited)
                return -1;  //-1代表初始化未成功
            int iret = 0;
            UInt32 pSmoothPointsNum = 0;
            IntPtr pSmoothPoints = (IntPtr)0;
            IntPtr parryLine = (IntPtr)0;
            IntPtr parryForceSp = (IntPtr)0;
            IntPtr parryLmtSp = (IntPtr)0;
            IntPtr parryR = (IntPtr)0;

            ZTrackSmooth.ZTS_Delete(pSmoothPoints);
            ZTrackSmooth.ZTS_Delete(parryLine);
            ZTrackSmooth.ZTS_Delete(parryForceSp);
            ZTrackSmooth.ZTS_Delete(parryLmtSp);
            ZTrackSmooth.ZTS_Delete(parryR);

            //使用函数平滑
            if (m_dLimitRArray.Length > 0)      //有设置非线性小圆限速
                iret = ZTrackSmooth.ZTS_ContinueSmoothAndSpeed2(g_handle, originalPos, Convert.ToUInt16(originalPos.Length / 2), 2, m_dDiserr, m_dSplineDis, m_dCornerAccel, m_fXYSpeed, m_dLimitRArray, m_dLimitRSpArray, (uint)m_dLimitRArray.Length, out pSmoothPoints, out parryLine, out parryForceSp, out parryLmtSp, out parryR, ref pSmoothPointsNum);
            else
                iret = ZTrackSmooth.ZTS_ContinueSmoothAndSpeed2(g_handle, originalPos, Convert.ToUInt16(originalPos.Length / 2), 2, m_dDiserr, m_dSplineDis, m_dCornerAccel, m_fXYSpeed, new double[] { 0.1, m_fLimitR }, new double[] { m_fXYSpeed, m_fXYSpeed }, 2, out pSmoothPoints, out parryLine, out parryForceSp, out parryLmtSp, out parryR, ref pSmoothPointsNum);
            //提出平滑后的轨迹
            double[] SmoothPos = new double[pSmoothPointsNum * 2];
            double[] SmoothSpeed = new double[pSmoothPointsNum];
            double[] SmoothLimSp = new double[pSmoothPointsNum];
            double[] SmoothR = new double[pSmoothPointsNum];

            Marshal.Copy(pSmoothPoints, SmoothPos, 0, (int)(pSmoothPointsNum * 2));
            Marshal.Copy(parryForceSp, SmoothSpeed, 0, (int)(pSmoothPointsNum));
            Marshal.Copy(parryLmtSp, SmoothLimSp, 0, (int)(pSmoothPointsNum));
            Marshal.Copy(parryR, SmoothR, 0, (int)(pSmoothPointsNum));
            StringBuilder cmdbuffack = new StringBuilder(2048);
            double rdpos = StartRDpos;
            //下发平滑轨迹
            for (uint i = 0; i < pSmoothPointsNum; i++)
            {
                float[] targetpos = new float[2];
                targetpos[0] = (float)SmoothPos[i * 2 + 0];
                targetpos[1] = (float)SmoothPos[i * 2 + 1];
                float runspeed = m_fXYSpeed;
                float limitspeed = m_fXYSpeed;

                runspeed = (float)SmoothSpeed[i];
                limitspeed = (float)SmoothLimSp[i];

                //计算该点需要转的角度值
                if (i < pSmoothPointsNum - 2 && i >= 0)
                {
                    double moveangle = CalculateAngleWithX((float)SmoothPos[(i) * 2 + 0], (float)SmoothPos[(i) * 2 + 1], (float)SmoothPos[(i + 1) * 2 + 0], (float)SmoothPos[(i + 1) * 2 + 1]);
                    rdpos = MoveR(moveangle, StartRDpos);
                }
                StartRDpos = (float)rdpos;
                if (m_b3FileDown) Z3pFile_LineString(targetpos[0], targetpos[1], rdpos, runspeed, limitspeed, i);
                else Command_LineString(targetpos[0], targetpos[1], rdpos, runspeed, limitspeed, i);
            }
            ZTrackSmooth.ZTS_Delete(pSmoothPoints);
            ZTrackSmooth.ZTS_Delete(parryLine);
            ZTrackSmooth.ZTS_Delete(parryForceSp);
            ZTrackSmooth.ZTS_Delete(parryLmtSp);
            ZTrackSmooth.ZTS_Delete(parryR);
            return iret;
        }
        #endregion

        ////经过点平滑算法
        //public int SmoothByZTrackDown2(double[] originalPos, ref float StartRDpos)
        //{
        //    //判断控制卡是否初始化成功
        //    if (!m_bInited)
        //        return -1;  //-1代表初始化未成功
        //    int iret = 0;
        //    UInt32 pSmoothPointsNum = 0;
        //    IntPtr pSmoothPoints = (IntPtr)0;


        //    ZTrackSmooth.ZTS_Delete(pSmoothPoints);
   
        //    //使用的参数
        //    uint axiscnt = 5;
        //    double stopangle = 90; //停止角度 超过这个角度的拐点减速到1 一般设置90即可
        //    uint nearCoefficient = 0;   //收敛系数、靠近系数，值越大，生成的平滑曲线越靠近原轨迹，但整体曲率也会越大,默认设置为0即可，如果遇到平滑曲线和原轨迹差距过大，才需要设置这个参数,更加靠近原轨迹的算法，但曲率也会更大，速度更慢;参数范围  2~10  ,推荐设置范围2~5
           
        //    iret = ZTrackSmooth.ZTrackSmooth_acrossDataPtsSmoothCurve_mm(originalPos, Convert.ToUInt16(originalPos.Length / axiscnt), axiscnt, stopangle, nearCoefficient, m_fXYSpeed, m_dCornerAccel, out pSmoothPoints, ref pSmoothPointsNum);
            
        //    //提出平滑后的轨迹
        //    double[] SmoothPos = new double[pSmoothPointsNum * (axiscnt+2)];
        //    Marshal.Copy(pSmoothPoints, SmoothPos, 0, (int)(pSmoothPointsNum * (axiscnt + 2)));


        //    StringBuilder cmdbuffack = new StringBuilder(2048);
        //    double rdpos = StartRDpos;
        //    //下发平滑轨迹
        //    for (uint i = 0; i < pSmoothPointsNum; i++)
        //    {
        //        float[] targetpos = new float[axiscnt];   //坐标位置
        //        targetpos[0] = (float)SmoothPos[i * axiscnt + 0];
        //        targetpos[1] = (float)SmoothPos[i * axiscnt + 1];
        //        targetpos[2] = (float)SmoothPos[i * axiscnt + 2];
        //        targetpos[3] = (float)SmoothPos[i * axiscnt + 3];
        //        targetpos[4] = (float)SmoothPos[i * axiscnt + 4];
        //        float runspeed = (float)SmoothPos[i * axiscnt  + 5];        //这个平滑后线段的速度
        //        double iforiflag = SmoothPos[i * axiscnt + 6];      //1是原始点

        //        //开始下发
        //        zmcaux.ZAux_Direct_SetForceSpeed(g_handle,m_nAxis_X, runspeed);
        //        zmcaux.ZAux_Direct_MoveAbsSp(g_handle,axiscnt,new int[] {m_nAxis_X,m_nAxis_Y,m_nAxis_Z,m_nAxis_A,m_nAxis_C) },new float[] { targetpos[0], targetpos[1], targetpos[2], targetpos[3], targetpos[4] });
        //    }
        //    ZTrackSmooth.ZTS_Delete(pSmoothPoints);
        //    return iret;
        //}

        #region 计算R轴转角

        public double CalculateAngleWithX(double x1, double y1, double x2, double y2)
        {

            // 计算向量的模长
            double length = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));

            // 计算角度（弧度）
            double radians = Math.Atan2(y2 - y1, x2 - x1);

            // 将弧度转换为度数
            double degrees = radians * (180.0 / Math.PI);

            return degrees;
        }
        //相对转绝对
        public double MoveR(double Absangle,double CurRDpos)
        {
            double lastAngle = CurRDpos;
            double newAngle = NormalizeAngle((float)Absangle);
            lastAngle = NormalizeAngle(lastAngle);
            return CurRDpos + MinAngleDifference(lastAngle, newAngle);
        }

        public static double MinAngleDifference(double angle1, double angle2)
        {
            double difference = Math.Abs(angle2 - angle1);
            double mindis = Math.Min(difference, 360 - difference);
            if (angle2 - angle1 >= 0)
            {
                if (difference <= 360 - difference) difference = difference;
                if (difference > 360 - difference) difference = -(360 - difference);
            }
            else if (angle2 - angle1 < 0)
            {
                if (difference <= 360 - difference) difference = -difference;
                if (difference > 360 - difference) difference = 360 - difference;
            }
            return difference;
        }

        public static double NormalizeAngle(double angle)
        {
            angle = angle % 360;
            if (angle < 0)
            {
                angle += 360;
            }
            return angle;
        }

        public double CalculateAngle(double Pos_x1, double Pos_y1, double Pos_x2, double Pos_y2, double Pos_x1_2, double Pos_y1_2, double Pos_x2_2, double Pos_y2_2)
        {

            // 计算向量AB和CD的模长和点积
            double abLength = Math.Sqrt(Math.Pow(Pos_x2 - Pos_x1, 2) + Math.Pow(Pos_y2 - Pos_y1, 2));
            double cdLength = Math.Sqrt(Math.Pow(Pos_x2_2 - Pos_x1_2, 2) + Math.Pow(Pos_y2_2 - Pos_y1_2, 2));
            double dotProduct = (Pos_x2 - Pos_x1) * (Pos_x2_2 - Pos_x1_2) + (Pos_y2 - Pos_y1) * (Pos_y2_2 - Pos_y1_2);

            // 计算cos(θ)和θ
            double cosTheta = dotProduct / (abLength * cdLength);
            double theta = Math.Acos(cosTheta); // θ以弧度为单位
                                                //Console.WriteLine("Angle between the vectors is: " + theta * (180 / Math.PI) + " degrees"); // 将弧度转换为度数
            double angle = theta * (180 / Math.PI);
            return angle;
        }
        #endregion

        #region 三次文件下发
        //  ZPJ3次文件运行初始化
        public void Z3pFile_Init()
        {
            int iret;
            uint iRemainSpace = 0;
            iret = zmcaux.ZAux_3FileRamDownBegin(g_handle, Z3P_FILE_NUM, ref iRemainSpace, "ZmcScan.z3p");		//开启3次文件动态加载
            m_Str3File.Length = 0;

            m_bStartFile3Flag = false;
            m_Str3File.Append($"BASE({m_nAxis_X},{m_nAxis_Y},{m_nAxis_Z},{m_nAxis_U})\r\n");   //设置运动
        }

        //生成闭合曲线起点 运动加落刀
        public void Z3pFile_StartString(double Xpos, double Ypos, double angle,ref float CurRDpos)
        {
            StringBuilder cmdbuffack = new StringBuilder(2048);
            //空移参数设置
            m_Str3File.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fCMoveSpeed})\r\n");   //设置空移速度
            m_Str3File.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fCMoveAccel})\r\n");   //设置空移加速度
            m_Str3File.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fCMoveDecel})\r\n");   //设置空移减速度
            m_Str3File.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fCMoveJerk})\r\n");   //设置空移JERK
            m_Str3File.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fCMoveSramp})\r\n");   //设置空移SRAMP
            m_Str3File.Append($"FORCE_SPEED={m_fCMoveSpeed}\r\n");   //设置空移速度
            double rDpos;
            rDpos = MoveR(angle, CurRDpos);//计算起始角度
            CurRDpos = (float)rDpos;
            //空移到起点
            m_Str3File.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZSafePos},{rDpos})\r\n");
            m_Str3File.Append($"WAIT IDLE\r\n");
            Console.WriteLine($"G00 X{Math.Round(Xpos, 4)} Y{Math.Round(Ypos, 4)}");
            //Z轴参数设置
            m_Str3File.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fZSpeed})\r\n");   //设置空移速度
            m_Str3File.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fZAccel})\r\n");   //设置空移加速度
            m_Str3File.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fZDecel})\r\n");   //设置空移减速度
            m_Str3File.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fZJerk})\r\n");   //设置空移JERK
            m_Str3File.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fZSramp})\r\n");   //设置空移SRAMP
            m_Str3File.Append($"FORCE_SPEED={m_fZSpeed}\r\n");   //设置空移速度

            //落刀
            m_Str3File.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZDownPos},{rDpos})\r\n");
            m_Str3File.Append($"WAIT IDLE\r\n");
            //落刀延时

            //切割轨迹起始参数设置
            if (m_bZsmoothMode == true)
            {
                m_Str3File.Append($"ZSMOOTH_START()AXIS({m_nAxis_X})\r\n");   //设置多段合一的小线段模式
            }

            m_Str3File.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fXYAccel})\r\n");   //设置切割加速度
            m_Str3File.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fXYDecel})\r\n");   //设置切割减速度
            m_Str3File.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fXYJerk})\r\n");   //设置切割JERK
            m_Str3File.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fXYSramp})\r\n");   //设置切割SRAMP
            m_Str3File.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fXYSpeed})\r\n");   //设置切割速度
            m_Str3File.Append($"FORCE_SPEED={m_fXYSpeed}\r\n");   //设置切割速度
            m_dSetSpeed = m_fXYSpeed;
            Z3pFile_Down();
        }
        //生成切割段字符串
        public void Z3pFile_LineString(double Xpos, double Ypos, double angle, float runspeed, float lmtspeed, uint num)
        {
            //移动命令
            if (m_dSetSpeed != runspeed)         //避免每条重复写速度，减小3次文件内容
            {
                m_dSetSpeed = runspeed;
                m_Str3File.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{runspeed})\r\n");   //设置速度
                m_Str3File.Append($"FORCE_SPEED={runspeed}\r\n");   //设置速度

            }
            m_Str3File.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZDownPos},{angle})\r\n");
            if (num > 0)
            {
                if (lmtspeed > 0)
                {

                    if (lmtspeed < runspeed - 1) m_Str3File.Append($"MOVELIMIT({lmtspeed} - 1)\r\n");
                }
            }
            Console.WriteLine($"G01 X{Math.Round(Xpos, 4)} Y{Math.Round(Ypos, 4)} S{runspeed} L{lmtspeed - 1}");
            Z3pFile_Down();
        }

        //生成闭合曲线起点 抬刀
        public void Z3pFile_EndString(double Xpos, double Ypos)
        {
            if (m_bZsmoothMode == true)
            {
                m_Str3File.Append($"ZSMOOTH_END()AXIS({m_nAxis_X})\r\n");   //设置多段合一的小线段模式
            }
            m_Str3File.Append($"WAIT IDLE\r\n");
            //Z轴参数设置
            m_Str3File.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fZSpeed})\r\n");   //设置Z速度
            m_Str3File.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fZAccel})\r\n");   //设置Z加速度
            m_Str3File.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fZDecel})\r\n");   //设置Z减速度
            m_Str3File.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fZJerk})\r\n");   //设置ZJERK
            m_Str3File.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fZSramp})\r\n");   //设置ZSRAMP
            m_Str3File.Append($"FORCE_SPEED={m_fZSpeed}\r\n");   //设置Z速度

            //抬刀
            m_Str3File.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZSafePos})\r\n");
            m_Str3File.Append($"WAIT IDLE\r\n");

            Z3pFile_Down();

        }

        //加载3次文件
        public void Z3pFile_Down()
        {
            //判断命令长度是否发送
            if (m_Str3File.Length > FILE3_MAX_CHAR - 1000)
            {
                //动态加载程序
                m_Str3File.Append("MOVE_RESUME\r\n");

                int iret = 0;
                uint nRemain = 0;

                //等待3次文件缓冲足够下发
                iret = zmcaux.ZAux_3FileRamGetRemainSpace(g_handle, Z3P_FILE_NUM, ref nRemain);
                while (nRemain <= (uint)m_Str3File.Length)
                {
                    iret = zmcaux.ZAux_3FileRamGetRemainSpace(g_handle, Z3P_FILE_NUM, ref nRemain);
                }

                //加载3次文件字符
                iret = zmcaux.ZAux_3FileRamDownPart(g_handle, Z3P_FILE_NUM, m_Str3File, (uint)m_Str3File.Length, ref nRemain); CommandHandler("ZAux_3FileRamDownPart",iret);
                //System.IO.File.AppendAllText(@"C:\Users\32367\Desktop\ZMC_3ZPJ.bas", m_3FileStr.ToString());
                m_Str3File.Length = 0;
                if (m_bStartFile3Flag == false)
                {
                    m_bStartFile3Flag = true;
                    iret = zmcaux.ZAux_Run3FileRam(g_handle, Z3P_FILE_NUM, Z3P_FILE_TASK); CommandHandler("ZAux_Run3FileRam", iret);	//运行3次文件
                }
            }
        }

        //ZPJ文件加载结束
        public void Z3pFile_End()
        {
            //关刀
            m_Str3File.Append($"WAIT IDLE\r\n");
            m_Str3File.Append("MOVE_RESUME\r\n");

            uint nRemain = 0;
            int iret = 0;
            //等待3次文件缓冲足够下发
            iret = zmcaux.ZAux_3FileRamGetRemainSpace(g_handle, Z3P_FILE_NUM, ref nRemain);
            while (nRemain <= (uint)m_Str3File.Length)
            {
                iret = zmcaux.ZAux_3FileRamGetRemainSpace(g_handle, Z3P_FILE_NUM, ref nRemain);
            }

            iret = zmcaux.ZAux_3FileRamDownPart(g_handle, Z3P_FILE_NUM, m_Str3File, (uint)m_Str3File.Length, ref nRemain); CommandHandler("ZAux_3FileRamDownPart", iret);
            //System.IO.File.AppendAllText(@"C:\Users\32367\Desktop\ZMC_3ZPJ.bas", m_3FileStr.ToString());
            m_Str3File.Length = 0;
            if (m_bStartFile3Flag == false)
            {
                m_bStartFile3Flag = true;
                iret = zmcaux.ZAux_Run3FileRam(g_handle, Z3P_FILE_NUM, Z3P_FILE_TASK); CommandHandler("ZAux_Run3FileRam", iret);//运行3次文件
            }

            //全部下载完成
            iret = zmcaux.ZAux_3FileRamDownEnd(g_handle, Z3P_FILE_NUM); CommandHandler("ZAux_3FileRamDownEnd", iret);
            m_bStartFile3Flag = false;
        }
        #endregion

        #region 自定义封装函数批量下发
        public void CommandIni()
        {
            StringBuilder cmdbuffack = new StringBuilder(2048);
            //选择轴组
            int iret = zmcaux.ZAux_DirectCommand(g_handle, $"BASE({m_nAxis_X},{m_nAxis_Y},{m_nAxis_Z},{m_nAxis_U})\r\n", cmdbuffack, 2048); CommandHandler("ZAux_DirectCommand", iret);
        }

        //生成闭合曲线起点 运动加落刀
        public void Command_StartString(double Xpos, double Ypos, double angle, ref float CurRDpos)
        {
            StringBuilder cmdbuffack = new StringBuilder(2048);
            StringBuilder cmdstr = new StringBuilder(2048);
            int iret = 0;
            //空移参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fCMoveSpeed})\r\n");   //设置空移速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fCMoveAccel})\r\n");   //设置空移加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fCMoveDecel})\r\n");   //设置空移减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fCMoveJerk})\r\n");   //设置空移JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fCMoveSramp})\r\n");   //设置空移SRAMP
            cmdstr.Append($"FORCE_SPEED={m_fCMoveSpeed}\r\n");   //设置空移速度
            double rDpos;
            rDpos = MoveR(angle, CurRDpos);//计算起始角度
            CurRDpos = (float)rDpos;
            //空移到起点
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZSafePos},{rDpos})\r\n");
            while (true)
            {
                int idle = 0;
                iret = zmcaux.ZAux_Direct_GetIfIdle(g_handle, m_nAxis_X, ref idle); CommandHandler("ZAux_Direct_GetIfIdle", iret);
                if (idle != 0) break;
            }

            //Z轴参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fZSpeed})\r\n");   //设置空移速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fZAccel})\r\n");   //设置空移加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fZDecel})\r\n");   //设置空移减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fZJerk})\r\n");   //设置空移JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fZSramp})\r\n");   //设置空移SRAMP
            cmdstr.Append($"FORCE_SPEED={m_fZSpeed}\r\n");   //设置空移速度

            //落刀
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZDownPos},{rDpos})\r\n");
            while (true)
            {
                int idle = 0;
                iret = zmcaux.ZAux_Direct_GetIfIdle(g_handle, m_nAxis_X, ref idle); CommandHandler("ZAux_Direct_GetIfIdle", iret);
                if (idle != 0) break;
            }
            //落刀延时

            //切割轨迹起始参数设置
            if (m_bZsmoothMode == true)
            {
                //cmdstr.Append($"ZSMOOTH_START()AXIS({m_nAxis_X})\r\n");   //设置多段合一的小线段模式
                iret = zmcaux.ZAux_Execute(g_handle, $"ZSMOOTH_START()AXIS({m_nAxis_X})\r\n", cmdbuffack, 2048); CommandHandler("ZAux_Execute", iret);
            }

            cmdstr.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fXYAccel})\r\n");   //设置切割加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fXYDecel})\r\n");   //设置切割减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fXYJerk})\r\n");   //设置切割JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fXYSramp})\r\n");   //设置切割SRAMP
            cmdstr.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fXYSpeed})\r\n");   //设置切割速度
            cmdstr.Append($"FORCE_SPEED={m_fXYSpeed}\r\n");   //设置切割速度
            m_dSetSpeed = m_fXYSpeed;
            //判断缓冲区是否有剩余
            while (true)
            {
                int showbuff = 0;
                zmcaux.ZAux_Direct_GetRemain_LineBuffer(g_handle, m_nAxis_X, ref showbuff);
                if (showbuff > 128) break;
            }
            iret = zmcaux.ZAux_DirectCommand(g_handle, cmdstr.ToString(), cmdbuffack, 2048); CommandHandler("ZAux_DirectCommand", iret);
        }

        //生成切割段字符串
        public void Command_LineString(double Xpos, double Ypos, double angle, float runspeed, float lmtspeed, uint num)
        {
            StringBuilder cmdbuffack = new StringBuilder(2048);
            StringBuilder cmdstr = new StringBuilder(2048);
            //移动命令
            if (m_dSetSpeed != runspeed)         //避免每条重复写速度，减小3次文件内容
            {
                m_dSetSpeed = runspeed;
                cmdstr.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{runspeed})\r\n");   //设置速度
                cmdstr.Append($"FORCE_SPEED={runspeed}\r\n");   //设置速度

            }
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZDownPos},{angle})\r\n");
            //判断缓冲区是否有剩余
            while (true)
            {
                int showbuff = 0;
                zmcaux.ZAux_Direct_GetRemain_LineBuffer(g_handle, m_nAxis_X, ref showbuff);
                if (showbuff > 128) break;
            }
            int iret = zmcaux.ZAux_DirectCommand(g_handle, cmdstr.ToString(), cmdbuffack, 2048); CommandHandler("ZAux_DirectCommand", iret);

            if (num > 0)
            {
                if (lmtspeed > 0)
                {

                    if (lmtspeed < runspeed - 1) //cmdstr.Append($"MOVELIMIT({lmtspeed} - 1)\r\n");
                        iret = zmcaux.ZAux_Direct_MoveLimit(g_handle,m_nAxis_X, lmtspeed-1); CommandHandler("ZAux_Direct_MoveLimit", iret);
                }
            }
          
        }

        //生成闭合曲线起点 抬刀
        public void Command_EndString(double Xpos, double Ypos)
        {
            StringBuilder cmdbuffack = new StringBuilder(2048);
            StringBuilder cmdstr = new StringBuilder(2048);
            int iret = 0;
            if (m_bZsmoothMode == true)
            {
                //cmdstr.Append($"ZSMOOTH_END()AXIS({m_nAxis_X})\r\n");   //设置多段合一的小线段模式
                iret = zmcaux.ZAux_Execute(g_handle, $"ZSMOOTH_END()AXIS({m_nAxis_X})\r\n", cmdbuffack, 2048); CommandHandler("ZAux_Execute", iret);
            }
            while (true)
            {
                int idle = 0;
                iret = zmcaux.ZAux_Direct_GetIfIdle(g_handle, m_nAxis_X, ref idle); CommandHandler("ZAux_Direct_GetIfIdle", iret);
                if (idle != 0) break;
            }
            //Z轴参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_nAxis_X},{m_fZSpeed})\r\n");   //设置Z速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_nAxis_X},{m_fZAccel})\r\n");   //设置Z加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_nAxis_X},{m_fZDecel})\r\n");   //设置Z减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_nAxis_X},{m_fZJerk})\r\n");   //设置ZJERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_nAxis_X},{m_fZSramp})\r\n");   //设置ZSRAMP
            cmdstr.Append($"FORCE_SPEED={m_fZSpeed}\r\n");   //设置Z速度

            //抬刀
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_fZSafePos})\r\n");
            while (true)
            {
                int idle = 0;
                iret = zmcaux.ZAux_Direct_GetIfIdle(g_handle, m_nAxis_X, ref idle); CommandHandler("ZAux_Direct_GetIfIdle", iret);
                if (idle != 0) break;
            }
            //判断缓冲区是否有剩余
            while (true)
            {
                int showbuff = 0;
                zmcaux.ZAux_Direct_GetRemain_LineBuffer(g_handle, m_nAxis_X, ref showbuff);
                if (showbuff > 128) break;
            }
           iret = zmcaux.ZAux_DirectCommand(g_handle, cmdstr.ToString(), cmdbuffack, 2048); CommandHandler("ZAux_DirectCommand", iret);
        }
        #endregion
    }
}
