using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using cszmcaux;
using ns_ZTrackSmooth;
using ZmotionCadDll;
using static ZmotionCadDll.ZmotionCad;

namespace WindowsFormsApp1
{
    

    internal class ZGCode
    {
        //定义全局变量（引用）
        public static GlobalFn m_GloFn = GlobalFn.GetInstance();

        public static void CadArraytoCode(Struct_ZCad_Array[] struct_Array,ref string basicStr,ref string gcodeStr,bool ifchoosecolor,bool ifdrawsmooth, int picboxWidth, int picboxHeight)
        {
            basicStr = "";
            gcodeStr = "";
            int iret = 0;
            //记录U轴坐标
            float RDpos = 0;
            iret = zmcaux.ZAux_Direct_GetDpos(m_GloFn.m_ZmotionCard.g_handle, m_GloFn.m_ZmotionCard.m_nAxis_U, ref RDpos); m_GloFn.m_ZmotionCard.CommandHandler("ZAux_Direct_GetDpos", iret);
            //解析轨迹下发
            CodeIni(ref basicStr,ref gcodeStr);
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
                if ((ifchoosecolor) && (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nChoose == 0)) continue;    
                switch (m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nItemtype)
                {
                    case ZmotionCad.ZCAD_ITEMTYPE_VECTLine:    //线型
                        if ((m_GloFn.m_ZCad.m_ZCad_ArrayInfo[i].m_nInVectFrist == 1) || (ifdownZ))              //是否轨迹起点起始
                        {
                            ifdownZ = false;
                            double StartAngle = m_GloFn.m_ZmotionCard.CalculateAngleWithX(Pos_x1, Pos_y1, Pos_x2, Pos_y2);
                            //下发空移落刀指令
                            Code_StartString(Pos_x1, Pos_y1, StartAngle, ref RDpos,ref basicStr,ref gcodeStr);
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
                                SmoothByZTrackDown2(OriginalPos.ToArray(), ref RDpos,ref basicStr,ref gcodeStr, ifdrawsmooth, picboxWidth, picboxHeight);
                                //下发抬刀动作
                                Code_EndString(Pos_x2, Pos_y2, ref basicStr, ref gcodeStr);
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
                            SmoothByZTrackDown2(OriginalPos.ToArray(), ref RDpos, ref basicStr, ref gcodeStr,ifdrawsmooth,picboxWidth,picboxHeight);
                            //下发抬刀动作
                            Code_EndString(Pos_x2, Pos_y2, ref basicStr, ref gcodeStr);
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
        }

        #region 具体解析
        public static void CodeIni(ref string basicStr, ref string gcodeStr)
        {
            basicStr += $"BASE({m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_nAxis_Y},{m_GloFn.m_ZmotionCard.m_nAxis_Z},{m_GloFn.m_ZmotionCard.m_nAxis_U})\r\n";
        }

        //生成闭合曲线起点 运动加落刀
        public static void Code_StartString(double Xpos, double Ypos, double angle, ref float CurRDpos, ref string basicStr, ref string gcodeStr)
        {
            StringBuilder cmdstr = new StringBuilder(2048);
            //空移参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fCMoveSpeed})\r\n");   //设置空移速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fCMoveAccel})\r\n");   //设置空移加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fCMoveDecel})\r\n");   //设置空移减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fCMoveJerk})\r\n");   //设置空移JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fCMoveSramp})\r\n");   //设置空移SRAMP
            cmdstr.Append($"FORCE_SPEED={m_GloFn.m_ZmotionCard.m_fCMoveSpeed}\r\n");   //设置空移速度
            double rDpos;
            rDpos = m_GloFn.m_ZmotionCard.MoveR(angle, CurRDpos);//计算起始角度
            CurRDpos = (float)rDpos;
            //空移到起点
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_GloFn.m_ZmotionCard.m_fZSafePos},{rDpos})\r\n");
            gcodeStr += $"G00 X{Math.Round(Xpos, 4)} Y{Math.Round(Ypos, 4)} Z{m_GloFn.m_ZmotionCard.m_fZSafePos} U{rDpos}\r\n";
            //Z轴参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZSpeed})\r\n");   //设置空移速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZAccel})\r\n");   //设置空移加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZDecel})\r\n");   //设置空移减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZJerk})\r\n");   //设置空移JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZSramp})\r\n");   //设置空移SRAMP
            cmdstr.Append($"FORCE_SPEED={m_GloFn.m_ZmotionCard.m_fZSpeed}\r\n");   //设置空移速度

            //落刀
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_GloFn.m_ZmotionCard.m_fZDownPos},{rDpos})\r\n");

            //切割轨迹起始参数设置
            if (m_GloFn.m_ZmotionCard.m_bZsmoothMode == true)
            {
                cmdstr.Append($"ZSMOOTH_START()AXIS({m_GloFn.m_ZmotionCard.m_nAxis_X})\r\n");   //设置多段合一的小线段模式
            }

            cmdstr.Append($"MOVE_PARA(ACCEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fXYAccel})\r\n");   //设置切割加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fXYDecel})\r\n");   //设置切割减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fXYJerk})\r\n");   //设置切割JERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fXYSramp})\r\n");   //设置切割SRAMP
            cmdstr.Append($"MOVE_PARA(SPEED,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fXYSpeed})\r\n");   //设置切割速度
            cmdstr.Append($"FORCE_SPEED={m_GloFn.m_ZmotionCard.m_fXYSpeed}\r\n");   //设置切割速度
            m_GloFn.m_ZmotionCard.m_dSetSpeed = m_GloFn.m_ZmotionCard.m_fXYSpeed;

            basicStr += cmdstr.ToString();
        }

        //生成切割段字符串
        public static void Code_LineString(double Xpos, double Ypos, double angle, float runspeed, float lmtspeed, uint num, ref string basicStr, ref string gcodeStr)
        {
            StringBuilder cmdstr = new StringBuilder(2048);
            //移动命令
            if (m_GloFn.m_ZmotionCard.m_dSetSpeed != runspeed)         //避免每条重复写速度，减小3次文件内容
            {
                m_GloFn.m_ZmotionCard.m_dSetSpeed = runspeed;
                cmdstr.Append($"MOVE_PARA(SPEED,{m_GloFn.m_ZmotionCard.m_nAxis_X},{runspeed})\r\n");   //设置速度
                cmdstr.Append($"FORCE_SPEED={runspeed}\r\n");   //设置速度

            }
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_GloFn.m_ZmotionCard.m_fZDownPos},{angle})\r\n");
            gcodeStr += $"G01 X{Math.Round(Xpos, 4)} Y{Math.Round(Ypos, 4)} Z{m_GloFn.m_ZmotionCard.m_fZDownPos} U{angle}\r\n";
            if (num > 0)
            {
                if (lmtspeed > 0)
                {

                    if (lmtspeed < runspeed - 1) cmdstr.Append($"MOVELIMIT({lmtspeed} - 1)\r\n");
                }
            }
            basicStr += cmdstr.ToString();
        }

        //生成闭合曲线起点 抬刀
        public static void Code_EndString(double Xpos, double Ypos, ref string basicStr, ref string gcodeStr)
        {
            StringBuilder cmdstr = new StringBuilder(2048);
            int iret = 0;
            if (m_GloFn.m_ZmotionCard.m_bZsmoothMode == true)
            {
                cmdstr.Append($"ZSMOOTH_END()AXIS({m_GloFn.m_ZmotionCard.m_nAxis_X})\r\n");   //设置多段合一的小线段模式
            }

            //Z轴参数设置
            cmdstr.Append($"MOVE_PARA(SPEED,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZSpeed})\r\n");   //设置Z速度
            cmdstr.Append($"MOVE_PARA(ACCEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZAccel})\r\n");   //设置Z加速度
            cmdstr.Append($"MOVE_PARA(DECEL,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZDecel})\r\n");   //设置Z减速度
            cmdstr.Append($"MOVE_PARA(JERK,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZJerk})\r\n");   //设置ZJERK
            cmdstr.Append($"MOVE_PARA(SRAMP,{m_GloFn.m_ZmotionCard.m_nAxis_X},{m_GloFn.m_ZmotionCard.m_fZSramp})\r\n");   //设置ZSRAMP
            cmdstr.Append($"FORCE_SPEED={m_GloFn.m_ZmotionCard.m_fZSpeed}\r\n");   //设置Z速度

            //抬刀
            cmdstr.Append($"MOVEABSSP({Math.Round(Xpos, 4)},{Math.Round(Ypos, 4)},{m_GloFn.m_ZmotionCard.m_fZSafePos})\r\n");
            gcodeStr += $"G00 X{Math.Round(Xpos, 4)} Y{Math.Round(Ypos, 4)} Z{m_GloFn.m_ZmotionCard.m_fZSafePos}\r\n";
            basicStr += cmdstr.ToString();
        }

        public static int SmoothByZTrackDown2(double[] originalPos, ref float StartRDpos, ref string basicStr, ref string gcodeStr,bool ifdrawsmooth, int picboxWidth, int picboxHeight)
        {
            //判断控制卡是否初始化成功
            if (!m_GloFn.m_ZmotionCard.m_bInited)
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
            if (m_GloFn.m_ZmotionCard.m_dLimitRArray.Length > 0)      //有设置非线性小圆限速
                iret = ZTrackSmooth.ZTS_ContinueSmoothAndSpeed2(m_GloFn.m_ZmotionCard.g_handle, originalPos, Convert.ToUInt16(originalPos.Length / 2), 2, m_GloFn.m_ZmotionCard.m_dDiserr, m_GloFn.m_ZmotionCard.m_dSplineDis, m_GloFn.m_ZmotionCard.m_dCornerAccel, m_GloFn.m_ZmotionCard.m_fXYSpeed, m_GloFn.m_ZmotionCard.m_dLimitRArray, m_GloFn.m_ZmotionCard.m_dLimitRSpArray, (uint)m_GloFn.m_ZmotionCard.m_dLimitRArray.Length, out pSmoothPoints, out parryLine, out parryForceSp, out parryLmtSp, out parryR, ref pSmoothPointsNum);
            else
                iret = ZTrackSmooth.ZTS_ContinueSmoothAndSpeed2(m_GloFn.m_ZmotionCard.g_handle, originalPos, Convert.ToUInt16(originalPos.Length / 2), 2, m_GloFn.m_ZmotionCard.m_dDiserr, m_GloFn.m_ZmotionCard.m_dSplineDis, m_GloFn.m_ZmotionCard.m_dCornerAccel, m_GloFn.m_ZmotionCard.m_fXYSpeed, new double[] { 0.1, m_GloFn.m_ZmotionCard.m_fLimitR }, new double[] { m_GloFn.m_ZmotionCard.m_fXYSpeed, m_GloFn.m_ZmotionCard.m_fXYSpeed }, 2, out pSmoothPoints, out parryLine, out parryForceSp, out parryLmtSp, out parryR, ref pSmoothPointsNum);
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
                float runspeed = m_GloFn.m_ZmotionCard.m_fXYSpeed;
                float limitspeed = m_GloFn.m_ZmotionCard.m_fXYSpeed;

                runspeed = (float)SmoothSpeed[i];
                limitspeed = (float)SmoothLimSp[i];

                //计算该点需要转的角度值
                if (i < pSmoothPointsNum - 2 && i >= 0)
                {
                    double moveangle = m_GloFn.m_ZmotionCard.CalculateAngleWithX((float)SmoothPos[(i) * 2 + 0], (float)SmoothPos[(i) * 2 + 1], (float)SmoothPos[(i + 1) * 2 + 0], (float)SmoothPos[(i + 1) * 2 + 1]);
                    rdpos = m_GloFn.m_ZmotionCard.MoveR(moveangle, StartRDpos);
                }
                StartRDpos = (float)rdpos;
                Code_LineString(targetpos[0], targetpos[1], rdpos, runspeed, limitspeed, i,ref basicStr,ref gcodeStr);
                if (ifdrawsmooth && i>0)    //需要绘制平滑后的轨迹
                {
                    double dXPrevPos_x1, dXPrevPos_x2, dXPrevPos_z1, dXPrevPos_y1, dXPrevPos_y2, dXPrevPos_z2;
                    //转换到对应绘图坐标上
                    dXPrevPos_x1 = (float)SmoothPos[(i-1) * 2 + 0] * m_GloFn.m_ZCad.m_dUnitsPerMm + m_GloFn.m_ZCad.m_dTranX;
                    dXPrevPos_x2 = (float)SmoothPos[i * 2 + 0] * m_GloFn.m_ZCad.m_dUnitsPerMm + m_GloFn.m_ZCad.m_dTranX;

                    dXPrevPos_y1 = picboxHeight - ((float)SmoothPos[(i-1) * 2 + 1] * m_GloFn.m_ZCad.m_dUnitsPerMm + m_GloFn.m_ZCad.m_dTranY);
                    dXPrevPos_y2 = picboxHeight - ((float)SmoothPos[i * 2 + 1] * m_GloFn.m_ZCad.m_dUnitsPerMm + m_GloFn.m_ZCad.m_dTranY);
                    m_GloFn.m_ZCad.g.DrawLine(new Pen(Color.Green, 1) , (int)dXPrevPos_x1, (int)dXPrevPos_y1, (int)dXPrevPos_x2, (int)dXPrevPos_y2);
                }
            }
            ZTrackSmooth.ZTS_Delete(pSmoothPoints);
            ZTrackSmooth.ZTS_Delete(parryLine);
            ZTrackSmooth.ZTS_Delete(parryForceSp);
            ZTrackSmooth.ZTS_Delete(parryLmtSp);
            ZTrackSmooth.ZTS_Delete(parryR);
            return iret;
        }
        #endregion
    }
}
