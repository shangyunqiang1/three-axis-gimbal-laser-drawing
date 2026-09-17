

using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Numerics;
/********************************** 函数 ************************************************
**--------------文件信息--------------------------------------------------------------------------------
**文件名: 
**创建人: tf
**时间: 2023/12/11
**描述: 轨迹平滑C#函数库 

**------------修订历史记录----------------------------------------------------------------------------

**		   
**------------------------------------------------------------------------------------------------------
********************************************************************************************************/


namespace ns_ZTrackSmooth
{
	 public class ZTrackSmooth
    {


        //错误码
        public const int ERR_SMOOTH_OFFSET = 100;


        public const int ERR_SMOOTH_OK = (0);

        public const int ERR_SMOOTH_DATAPOINTS_FEW = (ERR_SMOOTH_OFFSET + 1);   //拟合所需的数据点过少
        public const int ERR_SMOOTH_FUNCINPARAM_ERR = (ERR_SMOOTH_OFFSET + 2);  //函数输入的参数错误，比如指针为空等
        public const int ERR_SMOOTH_MEM_MALLOCFAIL = (ERR_SMOOTH_OFFSET + 3);   //内存分配失败
        public const int ERR_SMOOTH_GETBSPLINEPTS_FAIL = (ERR_SMOOTH_OFFSET + 4);   //获取样条点集失败
        public const int ERR_SMOOTH_GETDIVDATAPTS_FAIL = (ERR_SMOOTH_OFFSET + 5);   //获取拆分数据点失败
        public const int ERR_SMOOTH_GETDISDIVDATAPTS_FAIL = (ERR_SMOOTH_OFFSET + 6);    //获取数据点距离拆分失败
        public const int ERR_SMOOTH_MINERRFITBSPLINE_FAIL = (ERR_SMOOTH_OFFSET + 7);    //最小误差拟合失败
        public const int ERR_SMOOTH_BSPLINESEPARATE_FEW = (ERR_SMOOTH_OFFSET + 8);  //样条拆分段数过少，小于了BSPLINE_MINSEPARATE个数
        public const int ERR_SMOOTH_BSPLINEDATAPOINTS_FEW = (ERR_SMOOTH_OFFSET + 9);    //拟合样条的数据点太少
        public const int ERR_SMOOTH_TRACKTOOMUCH = (ERR_SMOOTH_OFFSET + 10);    //需要被平滑的连续轨迹点太多了，超过了设定值
        public const int ERR_SMOOTH_POINTSFEW = (ERR_SMOOTH_OFFSET + 11);   //需要被平滑的连续轨迹点太少了，少于3个，超过了设定值
        public const int ERR_SMOOTH_BSPLINECTRLFEW = (ERR_SMOOTH_OFFSET + 12);      //拟合样条的控制点太少，少于k个


        public const int ERR_SMOOTH_BSPLINE_KNOTS_NULL = (ERR_SMOOTH_OFFSET + 50);      			//节点矢量为空
        public const int ERR_SMOOTH_BSPLINE_DATANUM_LT_CTRLNUM  = (ERR_SMOOTH_OFFSET + 52);      	//数据点小于控制点个数
        public const int ERR_SMOOTH_BSPLINE_FUNC_PPARAM_NULL = (ERR_SMOOTH_OFFSET + 53);     		//函数输入参数（指针）为空
		public const int ERR_SMOOTH_BSPLINE_TWOPOINTSAME	 =		(ERR_SMOOTH_OFFSET + 54);         //传入的两个点相同
		
		
		
		/********************************************************
		描述：     //释放此库接口创建的内存
		输入：     //pointer:内存指向的地址

		输出：     //
		返回：     //
		*********************************************************/
		[DllImport("ZTrackSmooth.dll", EntryPoint = "ZTS_Delete", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern void ZTS_Delete( IntPtr pointer);
		
		
		/*************************************************************
		Description:    //给定一系列数据点，根据这些数据点去拟合2d平面圆, 数组形式
						返回圆的起始点、终止点、圆心、半径

		Input:          //pdataPoints：数据点数组
						//dataPtsCnt:数据点的个数
						//bcrossStartAndEndPointFlag:是否精确经过起始和终止点

		Output:         //arc:输出拟合之后圆信息结构，包括圆心、半径、起止点、方向、最大误差
						//pstartPts 圆的起点
						//pendPts   圆的终点
						//pcenter   圆的圆心
						//R			圆的半径
						//dir		圆的方向   =0逆时针   =1顺时针
						//pmaxErr   拟合后和数据点的最大误差值
		Return:         //错误码
		*************************************************************/
		[DllImport("ZTrackSmooth.dll", EntryPoint = "ZTS_fittingCircle2DArry", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZTS_fittingCircle2DArry(IntPtr pzmcHandle, double[] pDataPoints, UInt32 dataPtsCnt,byte bcrossStartAndEndPointFlag
			, double[] pstartPts, double[] pendPts, double[] pcenter, ref double R, ref double dir, ref double pmaxErr);
		
		
		
		
		
		/// <summary>
        /// 根据给定数据点（绝对坐标）,拟合通过给定数据点的4阶平滑曲线，返回平滑曲线坐标点集 ,多轴版本
        /// </summary>
		/// <param name="pDataPoints"> 数据点数组，依次排列，比如有3个轴的4个点 pDataPoints【0~2】是第一个点；【3~5】是第二个点。。 </param>
		/// <param name="pointsNum"> 数据点个数 </param>
		/// <param name="axisCnt"> 轴个数 </param>
		/// <param name="maxSpeed"> 默认100	曲线段计算的最高速度 </param>
		/// <param name="cornerAcc"> 曲线段的拐弯加速度	默认1500（设置越大，曲率较大的拐弯点速度更快） </param>
		/// <param name="BSplineDivi"> 平滑曲线段拆分的个数，传入点的总长度越长，细分段数应该越大 </param>
		/// <param name="pBSplinePointsArry"> 输出的样条点集一维数组，和输入的点格式一样
						///外部需要分配空间，大小为 new double【axisCnt*（BSplineDivi+1）+ 2*(BSplineDivi+1)】		
						///例如输入99个5轴数据点，分段成10000个平滑点，那么pBSplinePointsArry需要分配的大小为【5*（10000+1）+ 2*（10000+1）】
						///每[axisCnt+2]个数据元素个数为一个平滑点信息
						///每【axisCnt】个数据为一个平滑点， 【axisCnt+1】
						///【axisCnt+1】个数据为这个平滑点的速度
						///【axisCnt+2】个数据为这个平滑点是否为输入的数据点标志 
						///使用示例：
						/*
						for (uint32 i=0; i<BSplineDivi+1; i++)
						{
							FP64 point[axisCnt];		//平滑点
							FP64 speed;					//平滑点计算的速度
							FP64 bIsDataPoints;			//此平滑点是否为数据点
							//取平滑点：
							for (uint32 j=0; j<axisCnt; j++)
							{
								//发送运动时要用“moveabssp”指令，并在运动指令之前要写入每条运动的sp速度
								point[j] = pBSplinePointsArry[i*(axisCnt + 2) + j];		//依次取5个轴的坐标
							}
							speed = pBSplinePointsArry[i*(axisCnt + 2) + axisCnt]
							bIsDataPoints = pBSplinePointsArry[i*(axisCnt + 2) + axisCnt+1]
							
							force_speed(主轴) = speed;
							moveabssp（point[0],point[1]....point[j-1]）
						}
						*/
        /// <returns>错误码</returns>
        [DllImport("ZTrackSmooth.dll", EntryPoint = "ZTrackSmooth_acrossDataPtsSmoothCurve", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZTrackSmooth_acrossDataPtsSmoothCurve( double[] pDataPoints,UInt32 pointsNum,UInt32 axisCnt
		,double maxSpeed,double cornerAcc, UInt32 BSplineDivi, double[] pBSplinePointsArry);
		
		
		/*************************************************************
		Description:    // 通过设置参数用样条方式去连续平滑

		Input:          // pzmcHandle : 控制器句柄
		// pDataPoints : 数据点集(需要被拟合的坐标点集合)
						// dataPointsNum : 数据点个数
						// axisCnt ：轴数
						// disErr : 参考误差系数（设置越大，拐点处轨迹误差越大，默认可输入1）
						// splineDisPrecision ：样条最小线段的参考长度（设置的越小，样条拆分越细） 默认可输入0.1
						// cornerAccel ：拐弯加速度mm/s^2，例如700
						// maxSpeed : 规定的最大速度（mm/s） 例如50
						// plimitR ：限速半径数组，不同的限速半径对应不同的限速值
						// plimitRSp : 限速半径速度数组，和限速半径数组对应
						// limitRCnt: 限速半径的个数
						// 比如 plimitR（mm）：    2    5     10     20     30  ...
							   plimitRSp（mm/s）： 10   15    20     30     50  ...
						//
		Output:         // pSmoothPoints ：平滑过后的坐标点集 ，这个指针会在此函数中动态分配内存，所
								以在需要在外部调用之后用ZTS_Delete去释放
						// parryLmtSp：输出每个店限速(mm/s)，对应每条线段，用movelimit运行，<=0就不用设置
								这个指针会在此函数中动态分配内存，所以在需要在外部调用之后用ZTS_Delete去释放
						// parryForceSp：输出的每段force_speed运行速度
								这个指针会在此函数中动态分配内存，所以在需要在外部调用之后用ZTS_Delete去释放
						// pSmoothPointsNum ： 平滑过后的坐标点的个数
		Return:         // 错误码
		*************************************************************/
		
		[DllImport("ZTrackSmooth.dll", EntryPoint = "ZTS_ContinueSmoothAndSpeed", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZTS_ContinueSmoothAndSpeed( IntPtr pzmcHandle, double[] pDataPoints,UInt32 dataPointsNum,byte axisCnt
		, double disErr, double splineDisPrecision, double cornerAccel, double maxSpeed
		, double[] plimitR, double[] plimitRSp, UInt32 limitRCnt
		, out IntPtr pSmoothPoints, out IntPtr parryLine, out IntPtr parryForceSp, out IntPtr parryLmtSp, ref UInt32 pSmoothPointsNum);




        /*************************************************************
Description:    // 通过设置参数用样条方式去连续平滑 方式2，带输出每个点的曲率半径

Input:          // pzmcHandle : 控制器句柄
				// pDataPoints : 数据点集(需要被拟合的坐标点集合)
				// dataPointsNum : 数据点个数
				// axisCnt ：轴数
				// disErr : 参考误差系数（设置越大，拐点处轨迹误差越大，默认可输入1）
				// splineDisPrecision ：样条最小线段的参考长度（设置的越小，样条拆分越细） 默认可输入0.1，最大不要超过0.25
				// cornerAccel ：拐弯加速度mm/s^2，例如700
				// maxSpeed : 规定的最大速度（mm/s） 例如50
				// plimitR ：限速半径数组，不同的限速半径对应不同的限速值
				// plimitRSp : 限速半径速度数组，和限速半径数组对应
				// limitRCnt: 限速半径的个数
				// 比如 plimitR（mm）：    2    5     10     20     30  ...
					   plimitRSp（mm/s）： 10   15    20     30     50  ...
				//
Output:         // pSmoothPoints ：平滑过后的坐标点集 ，这个指针会在此函数中动态分配内存，所
						以在需要在外部调用之后用ZTS_Delete去释放
				// parryLmtSp：输出每个店限速(mm/s)，对应每条线段，用movelimit运行，<=0就不用设置
						这个指针会在此函数中动态分配内存，所以在需要在外部调用之后用ZTS_Delete去释放
				// parryForceSp：输出的每段force_speed运行速度
						这个指针会在此函数中动态分配内存，所以在需要在外部调用之后用ZTS_Delete去释放
				// parryR :  输出每个点的曲率半径
						这个指针会在此函数中动态分配内存，所以在需要在外部调用之后用ZTS_Delete去释放
				// pSmoothPointsNum ： 平滑过后的坐标点的个数
Return:         // 错误码
*************************************************************/
        [DllImport("ZTrackSmooth.dll", EntryPoint = "ZTS_ContinueSmoothAndSpeed2", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZTS_ContinueSmoothAndSpeed2(IntPtr pzmcHandle, double[] pDataPoints, UInt32 dataPointsNum, byte axisCnt
        , double disErr, double splineDisPrecision, double cornerAccel, double maxSpeed
        , double[] plimitR, double[] plimitRSp, UInt32 limitRCnt
        , out IntPtr pSmoothPoints, out IntPtr parryLine, out IntPtr parryForceSp, out IntPtr parryLmtSp, out IntPtr parryR,ref UInt32 pSmoothPointsNum);


        /*************************************************************
Description:    // 根据给定数据点,拟合4阶通过数据点的平滑曲线（控制点个数=数据点个数+2），
				//返回平滑曲线坐标点集 ,多轴版本，坐标后面跟着当前点是否坐标点
				// 通用版本  3轴轨迹如果超过90度的角直接走到点减速到1，不平滑 
				// 输入的轨迹点数据必须是mm单位
Input:          // pDataPoints ：	数据点数组，依次排列，比如有3个轴的4个点 pDataPoints【0~2】是第一个点；【3~5】是第二个点。。。
				// pointsNum :		数据点个数
				// axisCnt:			坐标轴个数
				// stopAngle:		停止角度 超过这个角度的拐点减速到1 一般设置90即可
				//nearCoefficient：		收敛系数、靠近系数，值越大，生成的平滑曲线越靠近原轨迹，但整体曲率也会越大
						默认设置为0即可，如果遇到平滑曲线和原轨迹差距过大，才需要设置这个参数
							更加靠近原轨迹的算法，但曲率也会更大，速度更慢
							参数范围  2~10  ,推荐设置范围2~5
				//"maxSpeed"		曲线段计算的最高速度 
				// "cornerAcc":		曲线段的拐弯加速度（设置越大，曲率较大的拐弯点速度更快）
				//
				//
Output:         //pBSplinePointsArry：输出的样条点集和是否通过给定点以及速度信息的一维数组
				//	每【axisCnt】个数据为一个平滑点
				//		【axisCnt】 数据为各轴平滑曲线的坐标点
				//		【axisCnt+1】数据为这个平滑点的速度
				//		【axisCnt+2】数据为这个平滑点是否为输入的数据点标志 
				//	接口内部会分配空间，大小为 new double【（axisCnt+2）*（psplinePtsCnt）】		
				//	例如输入99个5轴数据点，输出8000个平滑点，
				// 接口外部使用完毕后需要用zts_delete接口释放内存
				//psplinePtsCnt ： 输出的平滑点个数，平滑曲线段拆分的个数
Return:         // 错误码
*************************************************************/
        [DllImport("ZTrackSmooth.dll", EntryPoint = "ZTrackSmooth_acrossDataPtsSmoothCurve_mm", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.StdCall)]
        public static extern Int32 ZTrackSmooth_acrossDataPtsSmoothCurve_mm(double[] pDataPoints, UInt32 pointsNum, UInt32 axisCnt,
       double stopAngle, UInt32 nearCoefficient, double maxSpeed, double cornerAcc, out IntPtr pBSplinePointsArry, ref UInt32 psplinePtsCnt);

        public struct Point
        {
            public double X;
            public double Y;
            public int Spindex;
            public Point(double x, double y, int spindex) => (X, Y, Spindex) = (x, y, spindex);
        }

        public struct Arc
        {
            public Point Start;
            public Point Center;
            public Point End;
            public Point MidPoint;
            public double StartTangentAngle;
            public double EndTangentAngle;
            public int Spindex1;
            public int Spindex2;
            public bool IsClockwise;

            public Arc(Point start, Point center, Point end, Point midpoint,
                      double startAngle, double endAngle, int spindex1,
                      int spindex2, bool isclockwise) =>
                (Start, Center, End, MidPoint, StartTangentAngle, EndTangentAngle,
                 Spindex1, Spindex2, IsClockwise) =
                (start, center, end, midpoint, startAngle, endAngle,
                 spindex1, spindex2, isclockwise);
        }
        private const double Epsilon = 1e-10;
        private const int LookbackCount = 3;
        public static List<object> FitArcs(List<Point> points, double maxError)
        {
            var result = new List<object>();
            if (points == null || points.Count < 2) return result;

            Point currentTangent = GetInitialTangent(points);
            int startIndex = 0;

            while (startIndex < points.Count - 1)
            {
                int endIndex = FindBestArc(points, startIndex, currentTangent, maxError, out Arc? arc);

                if (arc.HasValue && endIndex > startIndex + 1)
                {
                    result.Add(arc.Value);
                    currentTangent = GetArcTangent(arc.Value);
                    startIndex = endIndex;
                }
                else
                {
                    result.Add(new Point(points[startIndex].X, points[startIndex].Y, startIndex));
                    startIndex++;
                }
            }

            if (startIndex == points.Count - 1)
            {
                result.Add(new Point(points[startIndex].X, points[startIndex].Y, startIndex));
            }

            return result;
        }

        private static int FindBestArc(List<Point> points, int startIndex,
                                     Point currentTangent, double maxError,
                                     out Arc? bestArc)
        {
            bestArc = null;
            int bestEndIndex = startIndex + 1;

            for (int endIndex = startIndex + 2; endIndex < points.Count; endIndex++)
            {
                if (TryFitArc(points, startIndex, endIndex, currentTangent,
                             out Arc arc, out double error) && error <= maxError)
                {
                    bestArc = arc;
                    bestEndIndex = endIndex;
                }
                else
                {
                    break;
                }
            }
            return bestEndIndex;
        }

        private static bool TryFitArc(List<Point> points, int startIndex, int endIndex,
                                    Point startTangent, out Arc arc, out double maxDeviation)
        {
            arc = default;
            maxDeviation = double.MaxValue;
            if (endIndex - startIndex < 2) return false;

            Point start = points[startIndex];
            Point end = points[endIndex];

            // 计算圆心（切线垂线与中垂线交点）
            Point mid = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2, 0);
            Point bisector = new Point(-(end.Y - start.Y), end.X - start.X, 0);
            Point normal = new Point(-startTangent.Y, startTangent.X, 0);

            double[,] A = { { bisector.X, bisector.Y }, { normal.X, normal.Y } };
            double[] B = {
            bisector.X * mid.X + bisector.Y * mid.Y,
            normal.X * start.X + normal.Y * start.Y
        };

            Point center = SolveLinearSystem(A, B);
            double radius = Distance(center, start);

            // 计算圆弧参数
            // 计算角度和方向
            double startAngle = Math.Atan2(start.Y - center.Y, start.X - center.X);
            double endAngle = Math.Atan2(end.Y - center.Y, end.X - center.X);

            // 运动方向预判
            bool isClockwise = (startAngle > endAngle);


            isClockwise = !isClockwise;
            // 边界处理：角度跨越π边界
            if (Math.Abs(startAngle - endAngle) > Math.PI)
            {
                isClockwise = !isClockwise;
            }


            // 计算中间点
            double midAngle = isClockwise ?
                LerpAngle(startAngle, endAngle, 0.5, false) :
                LerpAngle(startAngle, endAngle, 0.5, true);
            Point midPoint = new Point(
                center.X + radius * Math.Cos(midAngle),
                center.Y + radius * Math.Sin(midAngle),
                0
            );

            // 计算切线角度
            double startTangentAngle = (startAngle + (isClockwise ? 1 : -1) * Math.PI / 2) * 180 / Math.PI;
            double endTangentAngle = (endAngle + (isClockwise ? 1 : -1) * Math.PI / 2) * 180 / Math.PI;

            // 规范化角度
            startTangentAngle = NormalizeAngleDegrees(startTangentAngle);
            endTangentAngle = NormalizeAngleDegrees(endTangentAngle);

            // 计算最大偏差
            maxDeviation = CalculateMaxDeviation(points, startIndex, endIndex, center, radius);

            arc = new Arc(start, center, end, midPoint, startTangentAngle,
                         endTangentAngle, startIndex, endIndex, isClockwise);
            return true;
        }


        private static Point GetInitialTangent(List<Point> points)
        {
            Point dir = new Point(
                points[1].X - points[0].X,
                points[1].Y - points[0].Y,
                0
            );
            double length = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            return new Point(dir.X / length, dir.Y / length, 0);
        }

        private static Point GetArcTangent(Arc arc)
        {
            double angle = arc.EndTangentAngle * Math.PI / 180;
            return new Point(Math.Cos(angle), Math.Sin(angle), 0);
        }

        private static Point SolveLinearSystem(double[,] A, double[] B)
        {
            double det = A[0, 0] * A[1, 1] - A[0, 1] * A[1, 0];
            return new Point(
                (B[0] * A[1, 1] - B[1] * A[0, 1]) / det,
                (A[0, 0] * B[1] - A[1, 0] * B[0]) / det,
                0
            );
        }

        private static double Distance(Point a, Point b) =>
            Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

        private static double LerpAngle(double a, double b, double t, bool clockwise)
        {
            if (clockwise) { if (b > a) b -= 2 * Math.PI; }
            else { if (b < a) b += 2 * Math.PI; }
            return a + t * (b - a);
        }

        private static double NormalizeAngleDegrees(double angle)
        {
            angle = angle % 360;
            return angle < 0 ? angle + 360 : angle;
        }

        private static double CalculateMaxDeviation(List<Point> points,
                                                 int start, int end,
                                                 Point center, double radius)
        {
            double maxDeviation = 0;
            for (int i = start + 1; i < end; i++)
            {
                double distance = Distance(points[i], center);
                maxDeviation = Math.Max(maxDeviation, Math.Abs(distance - radius));
            }
            return maxDeviation;
        }





    }


}


