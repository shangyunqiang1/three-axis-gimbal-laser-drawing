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
    public partial class 参数窗口 : Form
    {
        //定义全局变量（引用）
        private GlobalFn m_GloFn = GlobalFn.GetInstance();
        public 参数窗口()
        {
            InitializeComponent();
            #region 读取参数
            m_GloFn.m_ZmotionCard.ReadPara();   //读取保存的轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
            ReadParaSetCtr();   //参数显示到控件
            刷新轴状态.Start();
            #endregion
        }
        private void 参数窗口_FormClosing(object sender, FormClosingEventArgs e)
        {
            SetAxisParaByCtr();     //控件数据设置到轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //之后设置一遍到轴参数上
            刷新轴状态.Enabled = false;
        }

        #region 轴参数设置到对应控件上
        public void ReadParaSetCtr()
        {
            //一圈脉冲数
            tb_X_OnePul.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_OnePul.ToString();
            tb_Y_OnePul.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_OnePul.ToString();
            tb_Z_OnePul.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_OnePul.ToString();
            tb_U_OnePul.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_OnePul.ToString();

            //减速比
            tb_X_Ratio.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Ratio.ToString();
            tb_Y_Ratio.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Ratio.ToString();
            tb_Z_Ratio.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Ratio.ToString();
            tb_U_Ratio.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Ratio.ToString();

            //导程
            tb_X_Lead.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Lead.ToString();
            tb_Y_Lead.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Lead.ToString();
            tb_Z_Lead.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Lead.ToString();
            tb_U_Lead.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Lead.ToString();

            //高速
            tb_X_HighSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_HighSpeed.ToString();
            tb_Y_HighSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_HighSpeed.ToString();
            tb_Z_HighSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_HighSpeed.ToString();
            tb_U_HighSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_HighSpeed.ToString();

            //中速
            tb_X_NormalSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_NormalSpeed.ToString();
            tb_Y_NormalSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_NormalSpeed.ToString();
            tb_Z_NormalSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_NormalSpeed.ToString();
            tb_U_NormalSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_NormalSpeed.ToString();

            //低速
            tb_X_LowSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_LowSpeed.ToString();
            tb_Y_LowSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_LowSpeed.ToString();
            tb_Z_LowSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_LowSpeed.ToString();
            tb_U_LowSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_LowSpeed.ToString();

            //加速度
            tb_X_Acc.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Acc.ToString();
            tb_Y_Acc.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Acc.ToString();
            tb_Z_Acc.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Acc.ToString();
            tb_U_Acc.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Acc.ToString();

            //减速度
            tb_X_Dec.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Dec.ToString();
            tb_Y_Dec.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Dec.ToString();
            tb_Z_Dec.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Dec.ToString();
            tb_U_Dec.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Dec.ToString();

            //Sramp
            tb_X_Sramp.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_Sramp.ToString();
            tb_Y_Sramp.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_Sramp.ToString();
            tb_Z_Sramp.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_Sramp.ToString();
            tb_U_Sramp.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_Sramp.ToString();

            //快减减速度
            tb_X_FastDec.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_FastDec.ToString();
            tb_Y_FastDec.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_FastDec.ToString();
            tb_Z_FastDec.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_FastDec.ToString();
            tb_U_FastDec.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_FastDec.ToString();

            //正向软限位
            tb_X_FsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Fs.ToString();
            tb_Y_FsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Fs.ToString();
            tb_Z_FsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Fs.ToString();
            tb_U_FsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Fs.ToString();

            //负向软限位
            tb_X_RsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Rs.ToString();
            tb_Y_RsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Rs.ToString();
            tb_Z_RsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Rs.ToString();
            tb_U_RsLimit.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Rs.ToString();

            //原点
            tb_X_DatumIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_DatumIn.ToString();
            tb_Y_DatumIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_DatumIn.ToString();
            tb_Z_DatumIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_DatumIn.ToString();
            tb_U_DatumIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_DatumIn.ToString();

            //正限位
            tb_X_fwdIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_FwdIn.ToString();
            tb_Y_fwdIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_FwdIn.ToString();
            tb_Z_fwdIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_FwdIn.ToString();
            tb_U_fwdIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_FwdIn.ToString();

            //负限位
            tb_X_RevIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_RevIn.ToString();
            tb_Y_RevIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_RevIn.ToString();
            tb_Z_RevIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_RevIn.ToString();
            tb_U_RevIn.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_RevIn.ToString();

            //回原速度
            tb_X_DatumSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_DatumSpeed.ToString();
            tb_Y_DatumSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumSpeed.ToString();
            tb_Z_DatumSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumSpeed.ToString();
            tb_U_DatumSp.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_DatumSpeed.ToString();

            //回原反找速度
            tb_X_Creep.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_Creep.ToString();
            tb_Y_Creep.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_Creep.ToString();
            tb_Z_Creep.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_Creep.ToString();
            tb_U_Creep.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_Creep.ToString();

            //回原偏移
            tb_X_DatumOffset.Text = m_GloFn.m_ZmotionCard.m_dAxis_X_DatumOffset.ToString();
            tb_Y_DatumOffset.Text = m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumOffset.ToString();
            tb_Z_DatumOffset.Text = m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumOffset.ToString();
            tb_U_DatumOffset.Text = m_GloFn.m_ZmotionCard.m_dAxis_U_DatumOffset.ToString();

            //回原类型
            tb_X_DatumType.Text = m_GloFn.m_ZmotionCard.m_nAxis_X_DatumType.ToString();
            tb_Y_DatumType.Text = m_GloFn.m_ZmotionCard.m_nAxis_Y_DatumType.ToString();
            tb_Z_DatumType.Text = m_GloFn.m_ZmotionCard.m_nAxis_Z_DatumType.ToString();
            tb_U_DatumType.Text = m_GloFn.m_ZmotionCard.m_nAxis_U_DatumType.ToString();

            //是否驱动器回零
            cb_X_IfBusHome.Checked = m_GloFn.m_ZmotionCard.m_bAxis_X_BusDatum;
            cb_Y_IfBusHome.Checked = m_GloFn.m_ZmotionCard.m_bAxis_Y_BusDatum;
            cb_Z_IfBusHome.Checked = m_GloFn.m_ZmotionCard.m_bAxis_Z_BusDatum;
            cb_U_IfBusHome.Checked = m_GloFn.m_ZmotionCard.m_bAxis_U_BusDatum;

            //空移
            tb_CSpeed.Text = m_GloFn.m_ZmotionCard.m_fCMoveSpeed.ToString();
            tb_CAccel.Text = m_GloFn.m_ZmotionCard.m_fCMoveAccel.ToString();
            tb_CDecel.Text = m_GloFn.m_ZmotionCard.m_fCMoveDecel.ToString();
            tb_CSramp.Text = m_GloFn.m_ZmotionCard.m_fCMoveSramp.ToString();
            tb_CJerk.Text = m_GloFn.m_ZmotionCard.m_fCMoveJerk.ToString();

            //抬落刀
            tb_ZSpeed.Text = m_GloFn.m_ZmotionCard.m_fZSpeed.ToString();
            tb_ZAccel.Text = m_GloFn.m_ZmotionCard.m_fZAccel.ToString();
            tb_ZDecel.Text = m_GloFn.m_ZmotionCard.m_fZDecel.ToString();
            tb_ZSramp.Text = m_GloFn.m_ZmotionCard.m_fZSramp.ToString();
            tb_ZJerk.Text = m_GloFn.m_ZmotionCard.m_fZJerk.ToString();
            tb_ZSafePos.Text = m_GloFn.m_ZmotionCard.m_fZSafePos.ToString();
            tb_ZDownPos.Text = m_GloFn.m_ZmotionCard.m_fZDownPos.ToString();

            //加工
            tb_MoveSpeed.Text = m_GloFn.m_ZmotionCard.m_fXYSpeed.ToString();
            tb_MoveAccel.Text = m_GloFn.m_ZmotionCard.m_fXYAccel.ToString();
            tb_MoveDecel.Text = m_GloFn.m_ZmotionCard.m_fXYDecel.ToString();
            tb_MoveSramp.Text = m_GloFn.m_ZmotionCard.m_fXYSramp.ToString();
            tb_MoveJerk.Text = m_GloFn.m_ZmotionCard.m_fXYJerk.ToString();

            //前瞻
            tb_CornerMode.Text = m_GloFn.m_ZmotionCard.m_nCornerMode.ToString();
            tb_LimitR.Text = m_GloFn.m_ZmotionCard.m_fLimitR.ToString();
            tb_MinSpeed.Text = m_GloFn.m_ZmotionCard.m_fLimitRMinSp.ToString();
            tb_Zsmooth.Text = m_GloFn.m_ZmotionCard.m_fZsmooth.ToString();
            tb_DecelAngle.Text = m_GloFn.m_ZmotionCard.m_fDecelAngle.ToString();
            tb_StopAngle.Text = m_GloFn.m_ZmotionCard.m_fStopAngle.ToString();

            tb_diserr.Text = m_GloFn.m_ZmotionCard.m_dDiserr.ToString();
            tb_SplineDis.Text = m_GloFn.m_ZmotionCard.m_dSplineDis.ToString();
            tb_CornerAcc.Text = m_GloFn.m_ZmotionCard.m_dCornerAccel.ToString();
            tb_LimitRArray.Text = "";
            tb_LimitSp.Text = "";
            for (int i = 0;i<m_GloFn.m_ZmotionCard.m_dLimitRArray.Length; i++)
            {
                if (i == 0)
                {
                    tb_LimitRArray.Text += m_GloFn.m_ZmotionCard.m_dLimitRArray[i];
                    tb_LimitSp.Text += m_GloFn.m_ZmotionCard.m_dLimitRSpArray[i];
                }
                else
                {
                    tb_LimitRArray.Text += "," + m_GloFn.m_ZmotionCard.m_dLimitRArray[i];
                    tb_LimitSp.Text += "," + m_GloFn.m_ZmotionCard.m_dLimitRSpArray[i];
                }
            }
            rb_DownByCmd.Checked = !m_GloFn.m_ZmotionCard.m_b3FileDown;
            rb_DownBy3File.Checked = m_GloFn.m_ZmotionCard.m_b3FileDown;
            cb_IfZsmoothMode.Checked = m_GloFn.m_ZmotionCard.m_bZsmoothMode;
        }
        #endregion

        #region 控件数据转换到轴参数
        public void SetAxisParaByCtr()
        {
            //一圈脉冲数
            m_GloFn.m_ZmotionCard.m_nAxis_X_OnePul = Convert.ToInt16(tb_X_OnePul.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_OnePul = Convert.ToInt16(tb_Y_OnePul.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_OnePul = Convert.ToInt16(tb_Z_OnePul.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_OnePul = Convert.ToInt16(tb_U_OnePul.Text);

            //减速比
            m_GloFn.m_ZmotionCard.m_dAxis_X_Ratio = Convert.ToDouble(tb_X_Ratio.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Ratio = Convert.ToDouble(tb_Y_Ratio.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Ratio = Convert.ToDouble(tb_Z_Ratio.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Ratio = Convert.ToDouble(tb_U_Ratio.Text);

            //导程
            m_GloFn.m_ZmotionCard.m_dAxis_X_Lead = Convert.ToDouble(tb_X_Lead.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Lead = Convert.ToDouble(tb_Y_Lead.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Lead = Convert.ToDouble(tb_Z_Lead.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Lead = Convert.ToDouble(tb_U_Lead.Text);

            //高速
            m_GloFn.m_ZmotionCard.m_dAxis_X_HighSpeed = Convert.ToDouble(tb_X_HighSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_HighSpeed = Convert.ToDouble(tb_Y_HighSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_HighSpeed = Convert.ToDouble(tb_Z_HighSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_HighSpeed = Convert.ToDouble(tb_U_HighSp.Text);

            //中速
            m_GloFn.m_ZmotionCard.m_dAxis_X_NormalSpeed = Convert.ToDouble(tb_X_NormalSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_NormalSpeed = Convert.ToDouble(tb_Y_NormalSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_NormalSpeed = Convert.ToDouble(tb_Z_NormalSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_NormalSpeed = Convert.ToDouble(tb_U_NormalSp.Text);

            //低速
            m_GloFn.m_ZmotionCard.m_dAxis_X_LowSpeed = Convert.ToDouble(tb_X_LowSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_LowSpeed = Convert.ToDouble(tb_Y_LowSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_LowSpeed = Convert.ToDouble(tb_Z_LowSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_LowSpeed = Convert.ToDouble(tb_U_LowSp.Text);

            //加速度
            m_GloFn.m_ZmotionCard.m_dAxis_X_Acc = Convert.ToDouble(tb_X_Acc.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Acc = Convert.ToDouble(tb_Y_Acc.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Acc = Convert.ToDouble(tb_Z_Acc.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Acc = Convert.ToDouble(tb_U_Acc.Text);

            //减速度
            m_GloFn.m_ZmotionCard.m_dAxis_X_Dec = Convert.ToDouble(tb_X_Dec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Dec = Convert.ToDouble(tb_Y_Dec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Dec = Convert.ToDouble(tb_Z_Dec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Dec = Convert.ToDouble(tb_U_Dec.Text);

            //Sramp
            m_GloFn.m_ZmotionCard.m_nAxis_X_Sramp = Convert.ToInt16(tb_X_Sramp.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_Sramp = Convert.ToInt16(tb_Y_Sramp.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_Sramp = Convert.ToInt16(tb_Z_Sramp.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_Sramp = Convert.ToInt16(tb_U_Sramp.Text);

            //快减减速度
            m_GloFn.m_ZmotionCard.m_dAxis_X_FastDec = Convert.ToDouble(tb_X_FastDec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_FastDec = Convert.ToDouble(tb_Y_FastDec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_FastDec = Convert.ToDouble(tb_Z_FastDec.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_FastDec = Convert.ToDouble(tb_U_FastDec.Text);

            //正向软限位
            m_GloFn.m_ZmotionCard.m_dAxis_X_Fs = Convert.ToDouble(tb_X_FsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Fs = Convert.ToDouble(tb_Y_FsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Fs = Convert.ToDouble(tb_Z_FsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Fs = Convert.ToDouble(tb_U_FsLimit.Text);

            //负向软限位
            m_GloFn.m_ZmotionCard.m_dAxis_X_Rs = Convert.ToDouble(tb_X_RsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Rs = Convert.ToDouble(tb_Y_RsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Rs = Convert.ToDouble(tb_Z_RsLimit.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Rs = Convert.ToDouble(tb_U_RsLimit.Text);

            //原点
            m_GloFn.m_ZmotionCard.m_nAxis_X_DatumIn = Convert.ToInt16(tb_X_DatumIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_DatumIn = Convert.ToInt16(tb_Y_DatumIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_DatumIn = Convert.ToInt16(tb_Z_DatumIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_DatumIn = Convert.ToInt16(tb_U_DatumIn.Text);

            //正限位
            m_GloFn.m_ZmotionCard.m_nAxis_X_FwdIn = Convert.ToInt16(tb_X_fwdIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_FwdIn = Convert.ToInt16(tb_Y_fwdIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_FwdIn = Convert.ToInt16(tb_Z_fwdIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_FwdIn = Convert.ToInt16(tb_U_fwdIn.Text);

            //负限位
            m_GloFn.m_ZmotionCard.m_nAxis_X_RevIn = Convert.ToInt16(tb_X_RevIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_RevIn = Convert.ToInt16(tb_Y_RevIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_RevIn = Convert.ToInt16(tb_Z_RevIn.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_RevIn = Convert.ToInt16(tb_U_RevIn.Text);

            //回原速度
            m_GloFn.m_ZmotionCard.m_dAxis_X_DatumSpeed = Convert.ToDouble(tb_X_DatumSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumSpeed = Convert.ToDouble(tb_Y_DatumSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumSpeed = Convert.ToDouble(tb_Z_DatumSp.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_DatumSpeed = Convert.ToDouble(tb_U_DatumSp.Text);

            //回原反找速度
            m_GloFn.m_ZmotionCard.m_dAxis_X_Creep = Convert.ToDouble(tb_X_Creep.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_Creep = Convert.ToDouble(tb_Y_Creep.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_Creep = Convert.ToDouble(tb_Z_Creep.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_Creep = Convert.ToDouble(tb_U_Creep.Text);

            //回原偏移
            m_GloFn.m_ZmotionCard.m_dAxis_X_DatumOffset = Convert.ToDouble(tb_X_DatumOffset.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumOffset = Convert.ToDouble(tb_Y_DatumOffset.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumOffset = Convert.ToDouble(tb_Z_DatumOffset.Text);
            m_GloFn.m_ZmotionCard.m_dAxis_U_DatumOffset = Convert.ToDouble(tb_U_DatumOffset.Text);

            //回原类型
            m_GloFn.m_ZmotionCard.m_nAxis_X_DatumType = Convert.ToInt16(tb_X_DatumType.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Y_DatumType = Convert.ToInt16(tb_Y_DatumType.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_Z_DatumType = Convert.ToInt16(tb_Z_DatumType.Text);
            m_GloFn.m_ZmotionCard.m_nAxis_U_DatumType = Convert.ToInt16(tb_U_DatumType.Text);

            //是否驱动器回零
            m_GloFn.m_ZmotionCard.m_bAxis_X_BusDatum = cb_X_IfBusHome.Checked;
            m_GloFn.m_ZmotionCard.m_bAxis_Y_BusDatum = cb_Y_IfBusHome.Checked;
            m_GloFn.m_ZmotionCard.m_bAxis_Z_BusDatum = cb_Z_IfBusHome.Checked;
            m_GloFn.m_ZmotionCard.m_bAxis_U_BusDatum = cb_U_IfBusHome.Checked;

            //空移
            m_GloFn.m_ZmotionCard.m_fCMoveSpeed = Convert.ToSingle(tb_CSpeed.Text);
            m_GloFn.m_ZmotionCard.m_fCMoveAccel = Convert.ToSingle(tb_CAccel.Text);
            m_GloFn.m_ZmotionCard.m_fCMoveDecel = Convert.ToSingle(tb_CDecel.Text);
            m_GloFn.m_ZmotionCard.m_fCMoveSramp = Convert.ToSingle(tb_CSramp.Text);
            m_GloFn.m_ZmotionCard.m_fCMoveJerk = Convert.ToSingle(tb_CJerk.Text);

            //抬落刀
            m_GloFn.m_ZmotionCard.m_fZSpeed = Convert.ToSingle(tb_ZSpeed.Text);
            m_GloFn.m_ZmotionCard.m_fZAccel = Convert.ToSingle(tb_ZAccel.Text);
            m_GloFn.m_ZmotionCard.m_fZDecel = Convert.ToSingle(tb_ZDecel.Text);
            m_GloFn.m_ZmotionCard.m_fZSramp = Convert.ToSingle(tb_ZSramp.Text);
            m_GloFn.m_ZmotionCard.m_fZJerk = Convert.ToSingle(tb_ZJerk.Text);
            m_GloFn.m_ZmotionCard.m_fZSafePos = Convert.ToSingle(tb_ZSafePos.Text);
            m_GloFn.m_ZmotionCard.m_fZDownPos = Convert.ToSingle(tb_ZDownPos.Text);

            //加工
            m_GloFn.m_ZmotionCard.m_fXYSpeed = Convert.ToSingle(tb_MoveSpeed.Text);
            m_GloFn.m_ZmotionCard.m_fXYAccel = Convert.ToSingle(tb_MoveAccel.Text);
            m_GloFn.m_ZmotionCard.m_fXYDecel = Convert.ToSingle(tb_MoveDecel.Text);
            m_GloFn.m_ZmotionCard.m_fXYSramp = Convert.ToSingle(tb_MoveSramp.Text);
            m_GloFn.m_ZmotionCard.m_fXYJerk = Convert.ToSingle(tb_MoveJerk.Text);

            //前瞻
            m_GloFn.m_ZmotionCard.m_nCornerMode = Convert.ToInt16(tb_CornerMode.Text);
            m_GloFn.m_ZmotionCard.m_fLimitR = Convert.ToSingle(tb_LimitR.Text);
            m_GloFn.m_ZmotionCard.m_fLimitRMinSp = Convert.ToSingle(tb_MinSpeed.Text);
            m_GloFn.m_ZmotionCard.m_fZsmooth = Convert.ToSingle(tb_Zsmooth.Text);
            m_GloFn.m_ZmotionCard.m_fDecelAngle = Convert.ToSingle(tb_DecelAngle.Text);
            m_GloFn.m_ZmotionCard.m_fStopAngle = Convert.ToSingle(tb_StopAngle.Text);

            m_GloFn.m_ZmotionCard.m_dDiserr = Convert.ToDouble(tb_diserr.Text);
            m_GloFn.m_ZmotionCard.m_dSplineDis = Convert.ToDouble(tb_SplineDis.Text);
            m_GloFn.m_ZmotionCard.m_dCornerAccel = Convert.ToDouble(tb_CornerAcc.Text);

            m_GloFn.m_ZmotionCard.m_dLimitRArray = Array.ConvertAll(tb_LimitRArray.Text.Split(','), double.Parse); // 将字符串数组转换为整数数组
            m_GloFn.m_ZmotionCard.m_dLimitRSpArray = Array.ConvertAll(tb_LimitSp.Text.Split(','), double.Parse); // 将字符串数组转换为整数数组

            m_GloFn.m_ZmotionCard.m_b3FileDown = rb_DownBy3File.Checked;
            m_GloFn.m_ZmotionCard.m_bZsmoothMode = cb_IfZsmoothMode.Checked;
        }
        #endregion

        #region 按钮响应

        #region 回原
        private void btn_X_SingleHome_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            int datumtype = m_GloFn.m_ZmotionCard.m_nAxis_X_DatumType;
            float homespeed = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_DatumSpeed;
            float creep = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_Creep;
            bool ifbushome = m_GloFn.m_ZmotionCard.m_bAxis_X_BusDatum;
            float homeoffset = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_DatumOffset;
            m_GloFn.m_ZmotionCard.AxisHome(axisnum,datumtype,homespeed,creep,ifbushome,homeoffset);
        }
        private void btn_Y_SingleHome_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            int datumtype = m_GloFn.m_ZmotionCard.m_nAxis_Y_DatumType;
            float homespeed = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumSpeed;
            float creep = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_Creep;
            bool ifbushome = m_GloFn.m_ZmotionCard.m_bAxis_Y_BusDatum;
            float homeoffset = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_DatumOffset;
            m_GloFn.m_ZmotionCard.AxisHome(axisnum, datumtype, homespeed, creep, ifbushome, homeoffset);
        }

        private void btn_Z_SingleHome_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            int datumtype = m_GloFn.m_ZmotionCard.m_nAxis_Z_DatumType;
            float homespeed = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumSpeed;
            float creep = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_Creep;
            bool ifbushome = m_GloFn.m_ZmotionCard.m_bAxis_Z_BusDatum;
            float homeoffset = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_DatumOffset;
            m_GloFn.m_ZmotionCard.AxisHome(axisnum, datumtype, homespeed, creep, ifbushome, homeoffset);
        }

        private void btn_U_SingleHome_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
            //恢复U轴插补速度计算
            int iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            int datumtype = m_GloFn.m_ZmotionCard.m_nAxis_U_DatumType;
            float homespeed = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_DatumSpeed;
            float creep = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_Creep;
            bool ifbushome = m_GloFn.m_ZmotionCard.m_bAxis_U_BusDatum;
            float homeoffset = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_DatumOffset;
            m_GloFn.m_ZmotionCard.AxisHome(axisnum, datumtype, homespeed, creep, ifbushome, homeoffset);
        }

        #endregion

        #region 定位
        private void btn_X_Move_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_X_HighSpeed;
            float movedis = Convert.ToSingle(tb_X_MoveDis.Text);
            bool ifabsmove = cb_X_IfAbs.Checked;
            if(ifabsmove) m_GloFn.m_ZmotionCard.AxisMoveAbs(axisnum,movesp,movedis);
            else m_GloFn.m_ZmotionCard.AxisMove(axisnum, movesp, movedis);
        }

        private void btn_Y_Move_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Y_HighSpeed;
            float movedis = Convert.ToSingle(tb_Y_MoveDis.Text);
            bool ifabsmove = cb_Y_IfAbs.Checked;
            if (ifabsmove) m_GloFn.m_ZmotionCard.AxisMoveAbs(axisnum, movesp, movedis);
            else m_GloFn.m_ZmotionCard.AxisMove(axisnum, movesp, movedis);
        }

        private void btn_Z_Move_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_Z_HighSpeed;
            float movedis = Convert.ToSingle(tb_Z_MoveDis.Text);
            bool ifabsmove = cb_Z_IfAbs.Checked;
            if (ifabsmove) m_GloFn.m_ZmotionCard.AxisMoveAbs(axisnum, movesp, movedis);
            else m_GloFn.m_ZmotionCard.AxisMove(axisnum, movesp, movedis);
        }
        private void btn_U_Move_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
            //恢复U轴插补速度计算
            int iret = zmcaux.ZAux_Direct_SetInterpFactor(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, 1); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_SetInterpFactor", iret);
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            float movesp = 0;
            if (radio_X_LowSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_LowSpeed;
            if (radio_X_NomalSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_NormalSpeed;
            if (radio_X_HighSp.Checked) movesp = (float)m_GloFn.m_ZmotionCard.m_dAxis_U_HighSpeed;
            float movedis = Convert.ToSingle(tb_U_MoveDis.Text);
            bool ifabsmove = cb_U_IfAbs.Checked;
            if (ifabsmove) m_GloFn.m_ZmotionCard.AxisMoveAbs(axisnum, movesp, movedis);
            else m_GloFn.m_ZmotionCard.AxisMove(axisnum, movesp, movedis);
        }



        #endregion

        #region 点动
        private void btn_X_RVmove_MouseDown(object sender, MouseEventArgs e)
        {
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上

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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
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
            SetAxisParaByCtr(); //先控件参数设置到实际轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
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
        #endregion

        #region 停止
        private void btn_X_Stop_Click(object sender, EventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_X;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Y_Stop_Click(object sender, EventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Y;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_Z_Stop_Click(object sender, EventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_Z;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        private void btn_U_Stop_Click(object sender, EventArgs e)
        {
            int axisnum = m_GloFn.m_ZmotionCard.m_nAxis_U;
            m_GloFn.m_ZmotionCard.AxisCancel(axisnum);
        }

        #endregion

        //参数保存
        private void btn_AxisParaSave_Click(object sender, EventArgs e)
        {
            SetAxisParaByCtr();     //控件数据设置到轴参数
            m_GloFn.m_ZmotionCard.WritePara();   //保存轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //之后设置一遍到轴参数上
        }

        //参数读取
        private void btn_AxisParaRead_Click(object sender, EventArgs e)
        {
            m_GloFn.m_ZmotionCard.ReadPara();   //读取保存的轴参数
            m_GloFn.m_ZmotionCard.AxisParaSet();    //读取参数出来之后设置一遍到轴参数上
            ReadParaSetCtr();   //参数显示到控件
        }

        #endregion

        private void 刷新轴状态_Tick(object sender, EventArgs e)
        {
            if (m_GloFn.m_ZmotionCard.m_bInited && m_GloFn.m_ZCad.m_bInited)
            {
                float Xdpos=0, Ydpos=0, Zdpos=0, Udpos=0;
                float Xmpos = 0, Ympos = 0, Zmpos = 0, Umpos = 0;
                int Xaxisstatus = 0;
                int Yaxisstatus = 0;
                int Zaxisstatus = 0;
                int Uaxisstatus = 0;

                int iret = 0;
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref Xdpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Y, ref Ydpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Z, ref Zdpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, ref Udpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
                txt_X_Dpos.Text = Xdpos.ToString();
                txt_Y_Dpos.Text = Ydpos.ToString();
                txt_Z_Dpos.Text = Zdpos.ToString();
                txt_U_Dpos.Text = Udpos.ToString();

                iret = zmcaux.ZAux_Direct_GetMpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref Xmpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetMpos", iret);
                iret = zmcaux.ZAux_Direct_GetMpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Y, ref Ympos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetMpos", iret);
                iret = zmcaux.ZAux_Direct_GetMpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Z, ref Zmpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetMpos", iret);
                iret = zmcaux.ZAux_Direct_GetMpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, ref Umpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetMpos", iret);
                txt_X_Mpos.Text = Xmpos.ToString();
                txt_Y_Mpos.Text = Ympos.ToString();
                txt_Z_Mpos.Text = Zmpos.ToString();
                txt_U_Mpos.Text = Umpos.ToString();

                iret = zmcaux.ZAux_Direct_GetAxisStatus(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_X, ref Xaxisstatus); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetAxisStatus", iret);
                iret = zmcaux.ZAux_Direct_GetAxisStatus(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Y, ref Yaxisstatus); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetAxisStatus", iret);
                iret = zmcaux.ZAux_Direct_GetAxisStatus(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_Z, ref Zaxisstatus); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetAxisStatus", iret);
                iret = zmcaux.ZAux_Direct_GetAxisStatus(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, ref Uaxisstatus); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetAxisStatus", iret);

                txt_X_AxisStatus.Text = Xaxisstatus.ToString();
                txt_Y_AxisStatus.Text = Yaxisstatus.ToString();
                txt_Z_AxisStatus.Text = Zaxisstatus.ToString();
                txt_U_AxisStatus.Text = Uaxisstatus.ToString();
            }
        }
    }
}
