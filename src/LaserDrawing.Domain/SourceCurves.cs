using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LaserDrawing.Domain;

/// <summary>纸面平面上的点（U/V，mm）。几何描述不复用带逐点元数据的 PaperPoint。</summary>
public readonly record struct PlanePoint(double U, double V)
{
    public static PlanePoint From(PaperPoint point) => new(point.U.Value, point.V.Value);
    public double DistanceTo(PlanePoint other) => Math.Sqrt((U - other.U) * (U - other.U) + (V - other.V) * (V - other.V));
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({U:F4}, {V:F4})");
}

/// <summary>
/// 一段源曲线参数区间上的曲率上界（曲线保真限速用）。<see cref="MaxCurvaturePerMm"/> 必须覆盖整个
/// 区间而不是某个采样点：限速取的是「区间内最紧的曲率」对应的速度上限，漏掉峰值会让实机在曲率峰处超速。
/// <see cref="DegenerateParameter"/> 给出无法给出有限曲率的参数位置与原因，调用方按明确失败处理，
/// 不允许把「算不出来」当成零曲率。
/// </summary>
public sealed record CurveCurvatureInterval(double MaxCurvaturePerMm, double? DegenerateParameter, string? Error)
{
    public static CurveCurvatureInterval Zero { get; } = new(0, null, null);

    public static CurveCurvatureInterval Degenerate(double parameter, string error) => new(0, parameter, error);

    /// <summary>局部直线：曲率恒为 0，没有向心限速，但也不是求解失败。</summary>
    public bool IsLocallyStraight => Error is null && DegenerateParameter is null && MaxCurvaturePerMm <= 0;

    /// <summary>与 <see cref="MaxCurvaturePerMm"/> 等价的最小半径（mm）；<see cref="IsLocallyStraight"/> 时为 null。</summary>
    public double? MinRadiusMm => IsLocallyStraight ? null : MaxCurvaturePerMm > 0 ? 1 / MaxCurvaturePerMm : null;
}

/// <summary>
/// 笔划首段所属的源曲线几何。描述与方向无关：同一条曲线无论沿哪个方向绘制都是同一条曲线，
/// 实际走向由该笔划首段的真实方向判定（见 <see cref="LeadInBuilder"/>）。直线段不携带描述，
/// 因为两根端点已经唯一确定它；携带描述的点一律按描述延长，不允许退回切线或弦线。
/// </summary>
public abstract record SourceCurve
{
    /// <summary>
    /// 判定「同一个接缝位置」的纸面位置容差（mm）。源曲线求值、离散与布局都会引入浮点误差，
    /// 但它远小于任何有意义的轮廓误差，因此只用于识别连续内部点，不能当作几何精度容差。
    /// </summary>
    public const double PositionToleranceMm = 1e-9;
    /// <summary>曲线延长算法版本：进入计划哈希，求解方式改变即使几何相同也必须让旧预检失效。</summary>
    public const int AlgorithmVersion = 2;

    public abstract string Kind { get; }

    /// <summary>供日志与错误信息阅读的简短描述。</summary>
    public abstract string Describe();

    /// <summary>进入计划哈希的几何身份：几何相同必须一致，且不依赖实例引用。</summary>
    public string Identity() => $"{Kind}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())))}";

    /// <summary>布局缩放（等比缩放加平移）后的同一曲线。</summary>
    public abstract SourceCurve Scale(double scale, double offsetU, double offsetV);

    public abstract bool TryEvaluate(double parameter, out PlanePoint point, out string? error);

    /// <summary>
    /// 反求点在曲线上的参数。点必须落在曲线上（容差内），否则返回失败；调用方据此拒绝
    /// 来路不明或与首段不符的几何描述。
    /// </summary>
    public abstract bool TryParameterAt(PlanePoint point, double toleranceMm, out double parameter, out string? error);

    /// <summary>参数是否以 2π 为周期（圆、椭圆）。判定首段走向时必须把角度差折算到最短弧。</summary>
    public abstract bool IsPeriodicParameter { get; }

    /// <summary>
    /// 从 parameter 处沿 direction（+1 表示首段沿参数增大方向绘制）的反向走 lengthMm 纸面弧长，
    /// 返回延长点参数。圆弧为解析解，椭圆与样条使用有误差控制的弧长积分与有界求根。
    /// </summary>
    public abstract bool TryBackwardParameter(double parameter, int direction, double lengthMm,
        out double extended, out string? error);

    /// <summary>
    /// 两个参数之间的纸面弧长（mm，带符号）。用于核对反向延长求得的距离，圆弧为解析解，
    /// 椭圆与样条用有误差控制的积分。
    /// </summary>
    public abstract bool TryArcLengthBetween(double from, double to, out double length, out string? error);

    /// <summary>参数处的局部曲率半径（纸面 mm）；退化或无法给出时返回 null。</summary>
    public abstract double? CurvatureRadius(double parameter);

    /// <summary>
    /// 参数周期；非周期曲线返回 null。用于把周期参数的段端点折算到同一个周期分支上：
    /// 圆、椭圆的采样角会跨过 2π（或 −π→π）的边界，直接拿两个角度组成区间会得到「几乎整周」的
    /// 假区间，曲率上界与接缝切线都会因此算错。
    /// </summary>
    public virtual double? ParameterPeriod => IsPeriodicParameter ? 2 * Math.PI : null;

    /// <summary>
    /// 把 <paramref name="to"/> 折算到「保持 [from, to] 方向与区间宽度不变」的最近周期分支。
    /// 只做整周期平移，因此参数区间长度与行进方向都不变；非周期参数原样返回。
    /// </summary>
    public double NormalizeParameter(double from, double to)
    {
        if (ParameterPeriod is not { } period || !(period > 0)) return to;
        if (!double.IsFinite(from) || !double.IsFinite(to)) return to;
        return to - period * Math.Round((to - from) / period);
    }

    /// <summary>
    /// 参数 from → to（按真实行进方向给出，可反向）覆盖区间上的曲率上界。用于曲线保真的向心限速：
    /// 实现必须覆盖整段而不是端点采样，漏掉区间内的曲率峰会让实机在峰处超出向心加速度上限。
    /// </summary>
    public abstract CurveCurvatureInterval CurvatureInterval(double from, double to);

    /// <summary>
    /// parameter 处沿参数增大方向的单位切向量。样条在节点处取该侧的单侧极限（求值跨度由参数决定），
    /// 因此接缝两侧各自得到自己的一侧切线。导数退化、分母过零或非有限值时返回 false 并给出原因，
    /// 调用方不得用 0° 掩盖失败。
    /// </summary>
    public abstract bool TryTangent(double parameter, out PlanePoint tangent, out string? error);

    /// <summary>
    /// 参数处的单位切向量（数值微分，步长按弧长有界缩放）：用于解析导数不便的调用方与独立校验，
    /// 不参与生产限速判定。
    /// </summary>
    public bool TryNumericalTangent(double parameter, double step, out PlanePoint tangent, out string? error)
    {
        tangent = default;
        error = null;
        if (!double.IsFinite(step) || step <= 0) { error = "切向量数值微分步长无效。"; return false; }
        if (!TryEvaluate(parameter + step, out var forward, out error)) return false;
        if (!TryEvaluate(parameter - step, out var backward, out error)) return false;
        var du = forward.U - backward.U;
        var dv = forward.V - backward.V;
        var length = Math.Sqrt(du * du + dv * dv);
        if (!double.IsFinite(length) || length <= 1e-15)
        {
            error = "切向量数值微分在给定步长下退化。";
            return false;
        }
        tangent = new(du / length, dv / length);
        return true;
    }

    protected abstract string Canonical();

    protected static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}

/// <summary>圆或圆弧：圆心与半径唯一确定，圆弧以外同样是同一条圆。</summary>
public sealed record ArcCurve(PlanePoint Center, double Radius) : SourceCurve
{
    public override string Kind => "arc";
    public override string Describe() => $"圆弧 R={Radius.ToString("F4", CultureInfo.InvariantCulture)} 圆心 {Center}";
    protected override string Canonical() => Invariant($"arc;{Center.U:R};{Center.V:R};{Radius:R}");

    public override SourceCurve Scale(double scale, double offsetU, double offsetV) =>
        new ArcCurve(new(Center.U * scale + offsetU, Center.V * scale + offsetV), Radius * scale);

    public override bool TryEvaluate(double parameter, out PlanePoint point, out string? error)
    {
        point = new(Center.U + Radius * Math.Cos(parameter), Center.V + Radius * Math.Sin(parameter));
        error = double.IsFinite(point.U) && double.IsFinite(point.V) ? null : "圆弧求值产生无效坐标。";
        return error is null;
    }

    public override bool TryParameterAt(PlanePoint point, double toleranceMm, out double parameter, out string? error)
    {
        parameter = 0;
        error = null;
        if (!double.IsFinite(Radius) || Radius <= 0) { error = "圆弧半径无效。"; return false; }
        var du = point.U - Center.U;
        var dv = point.V - Center.V;
        var distance = Math.Sqrt(du * du + dv * dv);
        if (!double.IsFinite(distance)) { error = "圆弧上的点坐标无效。"; return false; }
        if (Math.Abs(distance - Radius) > toleranceMm)
        {
            error = $"点 {point} 不在该圆弧上（半径偏差 {Math.Abs(distance - Radius):F6} mm）。";
            return false;
        }
        parameter = Math.Atan2(dv, du);
        return true;
    }

    public override bool TryBackwardParameter(double parameter, int direction, double lengthMm,
        out double extended, out string? error)
    {
        // 圆上弧长与圆心角是严格的正比关系，无需数值积分。
        extended = parameter - direction * lengthMm / Radius;
        error = double.IsFinite(extended) ? null : "圆弧延长距离超出有效数值范围。";
        return error is null;
    }

    public override double? CurvatureRadius(double parameter) => Radius;

    /// <summary>圆上曲率恒为 1/R：整段（含跨 2π 分支）都是这一个值。</summary>
    public override CurveCurvatureInterval CurvatureInterval(double from, double to)
    {
        if (!double.IsFinite(Radius) || Radius <= 0)
            return CurveCurvatureInterval.Degenerate(from, "圆弧半径无效，无法给出曲率上界。");
        if (!double.IsFinite(from) || !double.IsFinite(to))
            return CurveCurvatureInterval.Degenerate(double.IsFinite(from) ? from : to, "圆弧参数区间无效。");
        return new(1 / Radius, null, null);
    }

    public override bool TryTangent(double parameter, out PlanePoint tangent, out string? error)
    {
        tangent = default;
        error = null;
        if (!double.IsFinite(Radius) || Radius <= 0) { error = "圆弧半径无效，无法给出切向量。"; return false; }
        if (!double.IsFinite(parameter)) { error = "圆弧参数无效。"; return false; }
        // d/dθ (C + R·(cosθ, sinθ)) = R·(−sinθ, cosθ)，方向与参数增大方向一致。
        tangent = new(-Math.Sin(parameter), Math.Cos(parameter));
        return true;
    }

    public override bool IsPeriodicParameter => true;

    public override bool TryArcLengthBetween(double from, double to, out double length, out string? error)
    {
        length = Radius * (to - from);
        error = double.IsFinite(length) ? null : "圆弧弧长计算产生无效数值。";
        return error is null;
    }
}

/// <summary>
/// 椭圆：p(u) = Center + AxisU·cos u + AxisV·sin u。两条半轴向量互相垂直，缩放后仍然垂直。
/// 弧长没有初等原函数，延长必须用有误差控制的积分求解，不能用最小曲率半径当成圆。
/// </summary>
public sealed record EllipseCurve(PlanePoint Center, PlanePoint AxisU, PlanePoint AxisV) : SourceCurve
{
    public double MajorRadius => Math.Sqrt(AxisU.U * AxisU.U + AxisU.V * AxisU.V);
    public double MinorRadius => Math.Sqrt(AxisV.U * AxisV.U + AxisV.V * AxisV.V);

    public override string Kind => "ellipse";
    public override string Describe() => $"椭圆 半轴 {MajorRadius.ToString("F4", CultureInfo.InvariantCulture)}/" +
        $"{MinorRadius.ToString("F4", CultureInfo.InvariantCulture)} 圆心 {Center}";
    protected override string Canonical() => Invariant(
        $"ellipse;{Center.U:R};{Center.V:R};{AxisU.U:R};{AxisU.V:R};{AxisV.U:R};{AxisV.V:R}");

    public override SourceCurve Scale(double scale, double offsetU, double offsetV) => new EllipseCurve(
        new(Center.U * scale + offsetU, Center.V * scale + offsetV),
        new(AxisU.U * scale, AxisU.V * scale),
        new(AxisV.U * scale, AxisV.V * scale));

    public override bool TryEvaluate(double parameter, out PlanePoint point, out string? error)
    {
        point = new(Center.U + AxisU.U * Math.Cos(parameter) + AxisV.U * Math.Sin(parameter),
            Center.V + AxisU.V * Math.Cos(parameter) + AxisV.V * Math.Sin(parameter));
        error = double.IsFinite(point.U) && double.IsFinite(point.V) ? null : "椭圆求值产生无效坐标。";
        return error is null;
    }

    public override bool TryParameterAt(PlanePoint point, double toleranceMm, out double parameter, out string? error)
    {
        parameter = 0;
        error = null;
        var majorSquared = AxisU.U * AxisU.U + AxisU.V * AxisU.V;
        var minorSquared = AxisV.U * AxisV.U + AxisV.V * AxisV.V;
        if (!double.IsFinite(majorSquared) || !double.IsFinite(minorSquared) || majorSquared <= 0 || minorSquared <= 0)
        {
            error = "椭圆半轴向量无效。";
            return false;
        }
        var du = point.U - Center.U;
        var dv = point.V - Center.V;
        // 半轴向量正交，投影即参数方程的系数。
        var alpha = (du * AxisU.U + dv * AxisU.V) / majorSquared;
        var beta = (du * AxisV.U + dv * AxisV.V) / minorSquared;
        parameter = Math.Atan2(beta, alpha);
        if (!TryEvaluate(parameter, out var onCurve, out var evaluateError))
        {
            error = evaluateError;
            return false;
        }
        var deviation = onCurve.DistanceTo(point);
        if (!double.IsFinite(deviation) || deviation > toleranceMm)
        {
            error = $"点 {point} 不在该椭圆上（偏差 {deviation:F6} mm）。";
            return false;
        }
        return true;
    }

    /// <summary>∫|p'(u)|du，|p'(u)| = √(A²sin²u + B²cos²u)；用自适应 Simpson 控制误差。</summary>
    internal double ArcLength(double from, double to)
    {
        var major = MajorRadius;
        var minor = MinorRadius;
        if (!double.IsFinite(major) || !double.IsFinite(minor) || major <= 0 || minor <= 0) return double.NaN;
        var sign = to >= from ? 1.0 : -1.0;
        var value = AdaptiveIntegral.Integrate(
            u => Math.Sqrt(major * major * Math.Sin(u) * Math.Sin(u) + minor * minor * Math.Cos(u) * Math.Cos(u)),
            Math.Min(from, to), Math.Max(from, to));
        return double.IsFinite(value) ? sign * value : double.NaN;
    }

    public override bool TryBackwardParameter(double parameter, int direction, double lengthMm,
        out double extended, out string? error)
    {
        extended = parameter;
        error = null;
        var major = MajorRadius;
        var minor = MinorRadius;
        if (!double.IsFinite(major) || !double.IsFinite(minor) || major <= 0 || minor <= 0)
        {
            error = "椭圆半轴长度无效。";
            return false;
        }
        if (!double.IsFinite(lengthMm) || lengthMm < 0)
        {
            error = "椭圆延长距离无效。";
            return false;
        }
        // 弧长对参数的导数介于 min(A,B) 与 max(A,B) 之间，因此可以框出含根区间后二分。
        var low = lengthMm / Math.Max(major, minor);
        var high = lengthMm / Math.Min(major, minor);
        if (!double.IsFinite(low) || !double.IsFinite(high)) { error = "椭圆延长距离超出有效数值范围。"; return false; }
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var middle = (low + high) / 2;
            var reached = Math.Abs(ArcLength(parameter - direction * middle, parameter));
            if (!double.IsFinite(reached)) { error = "椭圆弧长积分产生无效数值。"; return false; }
            if (reached < lengthMm) low = middle;
            else high = middle;
            if (high - low <= 1e-14 * (1 + high)) break;
        }
        var length = (low + high) / 2;
        var actual = Math.Abs(ArcLength(parameter - direction * length, parameter));
        if (!double.IsFinite(actual) || Math.Abs(actual - lengthMm) > Math.Min(1e-6, lengthMm * 1e-6))
        {
            error = $"椭圆弧长求解未收敛（要求 {lengthMm:F6} mm，实得 {actual:F6} mm）。";
            return false;
        }
        extended = parameter - direction * length;
        return double.IsFinite(extended) ? true : Fail(out error, "椭圆延长点参数无效。");
    }

    public override double? CurvatureRadius(double parameter)
    {
        var major = MajorRadius;
        var minor = MinorRadius;
        if (!double.IsFinite(major) || !double.IsFinite(minor) || major <= 0 || minor <= 0) return null;
        var sin = Math.Sin(parameter);
        var cos = Math.Cos(parameter);
        var a = major * major * sin * sin + minor * minor * cos * cos;
        if (!double.IsFinite(a) || a <= 1e-18) return null;
        return Math.Pow(a, 1.5) / (major * minor);
    }

    public override bool IsPeriodicParameter => true;

    /// <summary>
    /// 椭圆参数区间上的曲率上界。解析求极值而不是采样端点：曲率
    /// κ(u) = A·B / (A²sin²u + B²cos²u)^{3/2}，其导数为零等价于 cos u·sin u = 0，
    /// 因此区间内可能的曲率极值只出现在 u 为 π/2 整数倍处（外加区间端点）。
    /// 参数周期为 2π，区间跨过分支时按多个不超过一个周期的子区间分别求解后取最大。
    /// </summary>
    public override CurveCurvatureInterval CurvatureInterval(double from, double to)
    {
        var major = MajorRadius;
        var minor = MinorRadius;
        if (!double.IsFinite(major) || !double.IsFinite(minor) || major <= 0 || minor <= 0)
            return CurveCurvatureInterval.Degenerate(from, "椭圆半轴长度无效，无法给出曲率上界。");
        if (!double.IsFinite(from) || !double.IsFinite(to))
            return CurveCurvatureInterval.Degenerate(double.IsFinite(from) ? from : to, "椭圆参数区间无效。");
        if (from == to) return CurvatureIntervalOfSinglePeriod(from, to);
        var twoPi = 2 * Math.PI;
        var shift = Math.Floor(Math.Min(from, to) / twoPi);
        var low = Math.Min(from, to) - shift * twoPi;
        var high = Math.Max(from, to) - shift * twoPi;
        var best = 0.0;
        var start = low;
        while (start < high)
        {
            // 切成不超过一个周期的子区间：单个子区间内参数连续、没有分支跳变。
            var end = Math.Min(start + twoPi, high);
            var piece = CurvatureIntervalOfSinglePeriod(start, end);
            if (piece.Error is not null) return piece;
            best = Math.Max(best, piece.MaxCurvaturePerMm);
            if (end <= start) break;
            start = end;
        }
        return new(best, null, null);
    }

    private CurveCurvatureInterval CurvatureIntervalOfSinglePeriod(double from, double to)
    {
        var low = Math.Min(from, to);
        var high = Math.Max(from, to);
        var maximum = Math.Max(CurvatureAt(low), CurvatureAt(high));
        // 极值候选：区间内 u = k·π/2 的全部整点。
        for (var k = (long)Math.Ceiling(low / (Math.PI / 2)); k <= (long)Math.Floor(high / (Math.PI / 2)); k++)
            maximum = Math.Max(maximum, CurvatureAt(k * Math.PI / 2));
        return double.IsFinite(maximum) ? new(maximum, null, null)
            : CurveCurvatureInterval.Degenerate(low, "椭圆曲率极值求解产生非有限数值。");

        double CurvatureAt(double parameter)
        {
            var radius = CurvatureRadius(parameter);
            if (radius is not { } value) return 0;
            return double.IsFinite(value) && value > 0 ? 1 / value : 0;
        }
    }

    public override bool TryTangent(double parameter, out PlanePoint tangent, out string? error)
    {
        tangent = default;
        error = null;
        if (!double.IsFinite(parameter)) { error = "椭圆参数无效。"; return false; }
        // dp/du = −AxisU·sin u + AxisV·cos u；半轴向量正交，因此该向量的长度就是参数速度。
        var du = -AxisU.U * Math.Sin(parameter) + AxisV.U * Math.Cos(parameter);
        var dv = -AxisU.V * Math.Sin(parameter) + AxisV.V * Math.Cos(parameter);
        var length = Math.Sqrt(du * du + dv * dv);
        if (!double.IsFinite(length) || length <= 1e-15)
        {
            error = "椭圆在该参数处导数退化，无法给出切向量。";
            return false;
        }
        tangent = new(du / length, dv / length);
        return true;
    }

    public override bool TryArcLengthBetween(double from, double to, out double length, out string? error)
    {
        length = ArcLength(from, to);
        error = double.IsFinite(length) ? null : "椭圆弧长积分产生无效数值。";
        return error is null;
    }

    private static bool Fail(out string? error, string message)
    {
        error = message;
        return false;
    }
}

/// <summary>齐次控制点 (X, Y, W)：X = w·u、Y = w·v。多项式样条的 W 恒为 1。</summary>
public readonly record struct HomogeneousControlPoint(double X, double Y, double W);

/// <summary>
/// B 样条的齐次表示：每个非零节点区间都提升为独立的 Bézier 段，因此段内求值就是该段的 Bézier 多项式。
/// 反向延长在有效域内沿真实曲线逐跨度累加；只有跨出参数域的部分才沿用边界跨度自身的多项式解析延续。
/// </summary>
public sealed record SplineShape(
    IReadOnlyList<HomogeneousControlPoint> ControlPoints, IReadOnlyList<double> Knots, int Degree)
{
    /// <summary>段控制点数量：次数加一。</summary>
    private int SpanControlPointCount => Degree + 1;

    /// <summary>
    /// 曲率上界估计的分辨率与收敛条件（曲线保真限速用）：每个跨度先取该数量的候选网格点，
    /// 再对每个候选点做三分搜索细化，细化到参数宽度小于
    /// <see cref="CurvatureSearchParameterTolerance"/> 或达到 <see cref="CurvatureSearchIterations"/> 上限。
    /// 求值总次数受 <see cref="CurvatureSearchEvaluationBudget"/> 约束，超预算返回明确失败。
    /// </summary>
    private const int CurvatureSearchSamplesPerSpan = 32;
    private const double CurvatureSearchParameterTolerance = 1e-6;
    private const int CurvatureSearchIterations = 60;
    private const int CurvatureSearchEvaluationBudget = 200_000;

    private int FirstSpan => Degree;

    private int LastSpan => ControlPoints.Count - 1;

    private bool IsValid =>
        Degree >= 1 && ControlPoints.Count > Degree && Knots.Count == ControlPoints.Count + Degree + 1 &&
        LastSpan >= FirstSpan;

    /// <summary>固定引入起点所在的 Bézier 跨度，使域外延长、离散与弧长核对始终使用同一多项式。</summary>
    internal SplineShape LeadInSpan(double parameter, int direction)
    {
        // 取正式首段前进侧的跨度，再把该跨度自身反向解析延长。
        var span = SpanAt(parameter, backwards: direction < 0);
        var controls = ControlPoints.Skip(span - Degree).Take(Degree + 1).ToArray();
        var knots = Enumerable.Repeat(Knots[span], Degree + 1)
            .Concat(Enumerable.Repeat(Knots[span + 1], Degree + 1)).ToArray();
        return new SplineShape(controls, knots, Degree);
    }

    /// <summary>
    /// 起点是否正好落在延长方向的节点上（含有效域两端）。是则延长可沿用绘制侧跨度的解析延续，
    /// 使到达起点时的切向与首段一致；否则起点在某一跨度内部，延长沿真实曲线走（可能跨过节点）。
    /// </summary>
    internal bool StartsAtExtensionKnot(double parameter, int direction)
    {
        var drawnSpan = SpanAt(parameter, backwards: direction < 0);
        var exit = direction > 0 ? Knots[drawnSpan] : Knots[drawnSpan + 1];
        return Math.Abs(parameter - exit) <= 1e-12 * (1 + Math.Abs(parameter));
    }

    /// <summary>
    /// 节点起笔时绘制侧跨度的解析延续能否独立延长 lengthMm。可行则引入按该单跨度归约处理
    /// （离散与弧长核对都在这条多项式上），否则改为沿真实曲线跨跨度延长。
    /// </summary>
    internal bool CanExtendAnalytically(double parameter, int direction, double lengthMm) =>
        SpanLength(SpanAt(parameter, backwards: direction < 0)) > 0 &&
        TryExtendAnalytically(SpanAt(parameter, backwards: direction < 0), parameter, lengthMm,
            downwards: direction > 0, out _, out _);

    /// <summary>求参数处的纸面点；参数超出有效域时同样按边界跨度的多项式解析求值。</summary>
    public bool TryEvaluate(double parameter, out PlanePoint point, out string? error)
    {
        point = default;
        error = null;
        if (!IsValid) { error = "样条几何描述无效。"; return false; }
        var span = SpanAt(parameter, backwards: false);
        return TryEvaluateSpan(span, LocalParameter(span, parameter), out point, out error);
    }

    /// <summary>
    /// 从 parameter 出发沿 direction（+1 = 首段沿参数增大方向绘制）反向走 lengthMm 纸面弧长。
    /// 起点恰在节点上（含有效域两端）时优先沿用绘制侧跨度的解析延续，保证到达起点时切向与首段一致；
    /// 该解析延续不可达（内部节点处的多项式延长受限）或起点在跨度内部时，改为沿真实曲线在有效域内
    /// 跨跨度延长。两条路径都不可达、导数退化、延长回折或求解不收敛时明确失败。
    /// </summary>
    public bool TryBackwardParameter(double parameter, int direction, double lengthMm,
        out double extended, out string? error)
    {
        extended = parameter;
        error = null;
        if (!IsValid) { error = "样条几何描述无效。"; return false; }
        if (!double.IsFinite(lengthMm) || lengthMm < 0) { error = "样条延长距离无效。"; return false; }
        if (!double.IsFinite(parameter)) { error = "样条参数无效。"; return false; }

        // 绘制沿参数增大方向（direction > 0）时，延长朝参数减小方向走，反之亦然。
        var downwards = direction > 0;
        var atKnot = StartsAtExtensionKnot(parameter, direction);
        if (atKnot)
        {
            var drawnSpan = SpanAt(parameter, backwards: direction < 0);
            if (SpanLength(drawnSpan) > 0 &&
                TryExtendAnalytically(drawnSpan, parameter, lengthMm, downwards, out extended, out _))
                return true;
        }

        // 沿真实曲线在有效域内跨跨度延长：逐跨度累加纸面弧长，目标落在哪个跨度就在其中二分求根。
        var remaining = lengthMm;
        var current = parameter;
        while (downwards ? current > Knots[FirstSpan] + 1e-12 : current < Knots[LastSpan + 1] - 1e-12)
        {
            var span = SpanAt(current, backwards: downwards);
            if (SpanLength(span) <= 0) { error = "样条几何描述无效。"; return false; }
            var tauFrom = LocalParameter(span, current);
            var tauExit = downwards ? 0.0 : 1.0;
            var toExit = LengthInSpan(span, tauFrom, tauExit);
            if (toExit is null) { error = "样条弧长积分产生无效数值。"; return false; }
            if (toExit.Value >= remaining)
            {
                // 目标落在当前跨度内：在起点与该跨度边界之间二分求剩余弧长对应的参数。
                if (!SolveWithinSpan(span, tauFrom, tauExit, remaining, out var tau, out error)) return false;
                extended = Knots[span] + tau * SpanLength(span);
                return double.IsFinite(extended) ? true : Fail(out error, "样条延长点参数无效。");
            }
            remaining -= toExit.Value;
            current = downwards ? Knots[span] : Knots[span + 1];
        }

        // 域内走完仍不足（开放曲线走到端点）：剩余长度由边界跨度解析延续。
        var continuationSpan = downwards ? FirstSpan : LastSpan;
        if (!TryExtendAnalytically(continuationSpan, current, remaining, downwards, out extended, out error))
        {
            error = "样条延长超出可求解范围，拒绝该笔划的关光引入。";
            return false;
        }
        return true;

        bool SolveWithinSpan(int span, double tauFrom, double tauExit, double target, out double tau, out string? solveError)
        {
            tau = tauFrom;
            solveError = null;
            // 域内积分沿真实曲线，弧长随参数位移单调递增，直接二分即可。
            var low = 0.0;
            var high = Math.Abs(tauExit - tauFrom);
            for (var iteration = 0; iteration < 200; iteration++)
            {
                var middle = (low + high) / 2;
                var value = LengthInSpan(span, tauFrom, tauFrom + (tauExit >= tauFrom ? middle : -middle));
                if (value is not { } length) { solveError = "样条弧长积分产生无效数值。"; return false; }
                if (length < target) low = middle;
                else high = middle;
                if (high - low <= 1e-14 * (1 + high)) break;
            }
            tau = tauFrom + (tauExit >= tauFrom ? 1 : -1) * (low + high) / 2;
            return double.IsFinite(tau);
        }
    }

    /// <summary>
    /// 把指定跨度自身的多项式解析延续 length 弧长，返回延长后的全局参数；失败时给出原因。
    /// 起点可以是合法的驻点（例如首两个控制点重合），此时一阶估计为零，改从有限的局部参数步长扩张区间。
    /// </summary>
    private bool TryExtendAnalytically(int span, double fromParameter, double length, bool downwards,
        out double result, out string? reason)
    {
        result = fromParameter;
        reason = null;
        if (SpanLength(span) <= 0) return false;
        var tau0 = LocalParameter(span, fromParameter);
        var slope = SlopeAt(span, tau0);
        var delta = slope is { } speed && double.IsFinite(speed) && speed > 1e-12
            ? length / speed : 1.0 / 16;
        if (!double.IsFinite(delta)) { reason = "样条延长距离超出有效数值范围。"; return false; }
        // 弧长是参数的单调函数；先按一阶估计扩张到覆盖剩余长度，再二分。
        var reached = LengthInSpan(span, tau0, tau0 + (downwards ? -delta : delta));
        for (var expansion = 0; expansion < 64 && reached is { } value && value < length; expansion++)
        {
            delta *= 2;
            if (!double.IsFinite(delta)) break;
            reached = LengthInSpan(span, tau0, tau0 + (downwards ? -delta : delta));
        }
        if (reached is not { } total || !double.IsFinite(total) || total < length)
        {
            reason = "样条延长超出可求解范围，拒绝该笔划的关光引入。";
            return false;
        }
        var low = 0.0;
        var high = delta;
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var middle = (low + high) / 2;
            var value = LengthInSpan(span, tau0, tau0 + (downwards ? -middle : middle));
            if (value is not { } probe) { reason = "样条弧长积分产生无效数值。"; return false; }
            if (probe < length) low = middle;
            else high = middle;
            if (high - low <= 1e-14 * (1 + high)) break;
        }
        var solved = (low + high) / 2;
        var actual = LengthInSpan(span, tau0, tau0 + (downwards ? -solved : solved));
        if (actual is not { } achieved || Math.Abs(achieved - length) > Math.Min(1e-6, Math.Max(1e-9, length * 1e-6)))
        {
            reason = $"样条弧长求解未收敛（要求 {length:F6} mm，实得 {actual?.ToString("F6", CultureInfo.InvariantCulture) ?? "无效"} mm）。";
            return false;
        }
        var tauExtended = tau0 + (downwards ? -solved : solved);
        if (!TryEvaluateSpan(span, tauExtended, out var point, out var evaluateError))
        {
            reason = evaluateError;
            return false;
        }
        if (!TryEvaluateSpan(span, tau0, out var origin, out var originError))
        {
            reason = originError;
            return false;
        }
        // 解析延续一旦出现回折，弧长与端点距离会明显脱节，此时按数值不稳定拒绝。
        var chord = point.DistanceTo(origin);
        if (!double.IsFinite(chord) || chord < length * 0.25)
        {
            reason = $"样条延长出现回折或数值不稳定（弧长 {length:F6} mm，端点距离 {chord:F6} mm）。";
            return false;
        }
        result = Knots[span] + tauExtended * SpanLength(span);
        return double.IsFinite(result);
    }

    /// <summary>用有界最近点搜索反求参数：样条没有解析反函数，但首段两端点的参数差决定延长方向。</summary>
    public bool TryParameterAt(PlanePoint point, double toleranceMm, out double parameter, out string? error)
    {
        parameter = 0;
        error = null;
        if (!IsValid) { error = "样条几何描述无效。"; return false; }
        var start = Knots[FirstSpan];
        var end = Knots[LastSpan + 1];
        if (!double.IsFinite(start) || !double.IsFinite(end) || end <= start)
        {
            error = "样条有效参数域无效。";
            return false;
        }
        const int samplesPerSpan = 32;
        var best = start;
        var bestDistance = double.PositiveInfinity;
        // 全域均匀采样会完全跳过短节点跨度；逐跨度寻找局部极小值并保留端点。
        for (var span = FirstSpan; span <= LastSpan; span++)
        {
            var lower = Knots[span];
            var upper = Knots[span + 1];
            if (!(upper > lower)) continue;
            var distances = new double[samplesPerSpan + 1];
            for (var index = 0; index <= samplesPerSpan; index++)
            {
                var candidate = lower + (upper - lower) * index / samplesPerSpan;
                distances[index] = DistanceInSpan(candidate);
                Consider(candidate, distances[index]);
            }
            for (var index = 0; index <= samplesPerSpan; index++)
            {
                if (index > 0 && distances[index] > distances[index - 1] ||
                    index < samplesPerSpan && distances[index] > distances[index + 1]) continue;
                var low = lower + (upper - lower) * Math.Max(0, index - 1) / samplesPerSpan;
                var high = lower + (upper - lower) * Math.Min(samplesPerSpan, index + 1) / samplesPerSpan;
                for (var iteration = 0; iteration < 96; iteration++)
                {
                    var left = low + (high - low) * 0.382;
                    var right = low + (high - low) * 0.618;
                    if (DistanceInSpan(left) <= DistanceInSpan(right)) high = right;
                    else low = left;
                    if (high - low <= 1e-14 * (1 + Math.Abs(high))) break;
                }
                var candidate = (low + high) / 2;
                Consider(candidate, DistanceInSpan(candidate));
            }
            double DistanceInSpan(double candidate) =>
                TryEvaluateSpan(span, LocalParameter(span, candidate), out var evaluated, out _)
                    ? evaluated.DistanceTo(point) : double.PositiveInfinity;
        }
        if (!double.IsFinite(bestDistance) || bestDistance > toleranceMm)
        {
            error = $"点 {point} 不在该样条上（偏差 {bestDistance:F6} mm）。";
            return false;
        }
        parameter = best;
        return true;

        void Consider(double candidate, double distance)
        {
            if (distance >= bestDistance) return;
            bestDistance = distance;
            best = candidate;
        }
    }

    public double? CurvatureRadius(double parameter)
    {
        if (!IsValid || !double.IsFinite(parameter)) return null;
        var span = SpanAt(parameter, backwards: false);
        var tau = LocalParameter(span, parameter);
        return CurvatureAt(span, tau);
    }

    /// <summary>
    /// 样条参数区间上的曲率上界：有界自适应细分求「区间最大曲率」。
    /// 每条被区间覆盖的 Bézier 跨度先按固定分辨率建立候选网格，再对每个候选点两侧各扩张一个格距
    /// 做三分搜索细化（曲率在每个跨度内可能多次起伏，不能只取端点），细化到参数宽度小于
    /// <see cref="CurvatureSearchParameterTolerance"/> 或达到迭代上限。
    /// 这是有界自适应估计而不是零误差的数学上界证明：分辨率与收敛容差在下方常量中给出，
    /// 导数退化（分母过零、速度平方为零、非有限值）返回明确的失败原因，绝不当成零曲率。
    /// </summary>
    public CurveCurvatureInterval CurvatureInterval(double from, double to)
    {
        if (!IsValid) return CurveCurvatureInterval.Degenerate(0, "样条几何描述无效，无法给出曲率上界。");
        if (!double.IsFinite(from) || !double.IsFinite(to))
            return CurveCurvatureInterval.Degenerate(double.IsFinite(from) ? from : to, "样条参数区间无效。");
        var low = Math.Min(from, to);
        var high = Math.Max(from, to);
        var best = 0.0;
        var evaluated = 0;
        for (var span = FirstSpan; span <= LastSpan; span++)
        {
            var lower = Knots[span];
            var upper = Knots[span + 1];
            if (!(upper > lower) || upper < low || lower > high) continue;
            var segmentLow = Math.Max(lower, low);
            var segmentHigh = Math.Min(upper, high);
            if (segmentHigh < segmentLow) continue;
            var tauLow = Math.Clamp(LocalParameter(span, segmentLow), 0, 1);
            var tauHigh = Math.Clamp(LocalParameter(span, segmentHigh), 0, 1);
            if (tauHigh < tauLow) (tauLow, tauHigh) = (tauHigh, tauLow);
            var steps = Math.Max(1, (int)Math.Ceiling((tauHigh - tauLow) * CurvatureSearchSamplesPerSpan));
            var width = (tauHigh - tauLow) / steps;
            for (var index = 0; index <= steps; index++)
            {
                var tau = tauLow + width * index;
                var sample = MaxCurvatureNear(span, tau, width, ref evaluated, out var error);
                if (error is not null) return CurveCurvatureInterval.Degenerate(span, error);
                best = Math.Max(best, sample);
            }
        }
        return new(best, null, null);
    }

    /// <summary>候选点 τ 附近（±width）的最大曲率；width 为 0 时只取该点。</summary>
    private double MaxCurvatureNear(int span, double tau, double width, ref int evaluated, out string? error)
    {
        error = null;
        var low = Math.Max(0, tau - width);
        var high = Math.Min(1, tau + width);
        var at = CurvatureOrDegenerate(span, tau, ref evaluated, out error);
        if (error is not null) return 0;
        if (high - low <= CurvatureSearchParameterTolerance) return at;
        var left = low;
        var right = high;
        for (var iteration = 0; iteration < CurvatureSearchIterations && right - left > CurvatureSearchParameterTolerance; iteration++)
        {
            var first = left + (right - left) / 3;
            var second = right - (right - left) / 3;
            var firstValue = CurvatureOrDegenerate(span, first, ref evaluated, out error);
            if (error is not null) return 0;
            var secondValue = CurvatureOrDegenerate(span, second, ref evaluated, out error);
            if (error is not null) return 0;
            if (firstValue < secondValue) left = first;
            else right = second;
            at = Math.Max(at, Math.Max(firstValue, secondValue));
        }
        return at;
    }

    private double CurvatureOrDegenerate(int span, double tau, ref int evaluated, out string? error)
    {
        error = null;
        evaluated++;
        if (evaluated > CurvatureSearchEvaluationBudget)
        {
            error = $"样条曲率上界估计超过 {CurvatureSearchEvaluationBudget} 次求值预算。";
            return 0;
        }
        if (!TryDerivatives(span, tau, out var first, out var second, out var derivativeError))
        {
            error = $"{derivativeError}（跨度 {span}、局部参数 {tau:R}）";
            return 0;
        }
        var speedSquared = first.U * first.U + first.V * first.V;
        if (!double.IsFinite(speedSquared))
        {
            error = $"样条导数非有限（跨度 {span}、局部参数 {tau:R}）。";
            return 0;
        }
        // 速度平方为零是参数化驻点：曲率未定义，按明确失败处理，不能当成零曲率。
        if (speedSquared <= 1e-18)
        {
            if (IsInteriorOfDegenerateSpan(span, tau)) return 0;
            error = $"样条一阶导数在跨度 {span} 局部参数 {tau:R} 处退化，无法给出曲率。";
            return 0;
        }
        var cross = first.U * second.V - first.V * second.U;
        var curvature = Math.Abs(cross) / (speedSquared * Math.Sqrt(speedSquared));
        if (!double.IsFinite(curvature))
        {
            error = $"样条曲率非有限（跨度 {span}、局部参数 {tau:R}）。";
            return 0;
        }
        return curvature;
    }

    /// <summary>
    /// 跨度内部是否整段退化（所有控制点重合）。这种跨度没有曲线几何，按零曲率处理并在曲线保真诊断中
    /// 记为「退化跨度」；只有单点退化才作为失败上报。
    /// </summary>
    private bool IsInteriorOfDegenerateSpan(int span, double tau)
    {
        if (tau <= 0 || tau >= 1) return false;
        var first = ControlPoints[span - Degree];
        for (var index = span - Degree + 1; index <= span; index++)
        {
            var control = ControlPoints[index];
            if (control.W != first.W || control.X != first.X || control.Y != first.Y) return false;
        }
        return true;
    }

    private double CurvatureAt(int span, double tau)
    {
        if (!TryDerivatives(span, tau, out var first, out var second, out _)) return double.NaN;
        var speedSquared = first.U * first.U + first.V * first.V;
        if (!double.IsFinite(speedSquared) || speedSquared <= 1e-18) return double.NaN;
        var cross = first.U * second.V - first.V * second.U;
        var speed = Math.Sqrt(speedSquared);
        var curvature = Math.Abs(cross) / (speedSquared * speed);
        return double.IsFinite(curvature) ? curvature : double.NaN;
    }

    /// <summary>参数处沿参数增大方向的单位切向量（单侧极限由包含该参数的跨度决定）。</summary>
    public bool TryTangent(double parameter, out PlanePoint tangent, out string? error)
    {
        tangent = default;
        error = null;
        if (!IsValid) { error = "样条几何描述无效。"; return false; }
        if (!double.IsFinite(parameter)) { error = "样条参数无效。"; return false; }
        var span = SpanAt(parameter, backwards: false);
        var tau = LocalParameter(span, parameter);
        if (!TryDerivatives(span, tau, out var first, out _, out var derivativeError))
        {
            error = derivativeError;
            return false;
        }
        var length = Math.Sqrt(first.U * first.U + first.V * first.V);
        if (!double.IsFinite(length) || length <= 1e-15)
        {
            error = $"样条在参数 {parameter:R} 处一阶导数退化，无法给出切向量。";
            return false;
        }
        tangent = new(first.U / length, first.V / length);
        return true;
    }

    /// <summary>
    /// parameter 是否为输入样条的真实非光滑内部节点（重数 >= 次数，即两个独立 Bézier 段的接缝）且
    /// 落在有效参数域内部。这类节点属于真实接缝，曲线保真可以在此零速；光滑节点、拐点与曲率极值不是。
    /// </summary>
    public bool IsNonSmoothInteriorKnot(double parameter)
    {
        if (!IsValid || !double.IsFinite(parameter)) return false;
        var domainStart = Knots[FirstSpan];
        var domainEnd = Knots[LastSpan + 1];
        if (parameter <= domainStart || parameter >= domainEnd) return false;
        var matches = 0;
        foreach (var knot in Knots)
        {
            if (knot == parameter) matches++;
        }
        // 提升节点矢量后每个非零区间都是独立 Bézier 段：重数达到次数即段间接缝（内部非光滑节点）。
        return matches > Degree;
    }

    /// <summary>
    /// 两个参数之间的纸面弧长（mm，带符号）。有效域内按跨度累加；超出有效域的一段沿用边界跨度的
    /// 多项式，与反向延长使用同一约定，因此可以核对延长后的距离。
    /// </summary>
    public bool TryArcLengthBetween(double from, double to, out double length, out string? error)
    {
        length = 0;
        error = null;
        if (!IsValid) { error = "样条几何描述无效。"; return false; }
        if (!double.IsFinite(from) || !double.IsFinite(to)) { error = "样条参数无效。"; return false; }
        var domainStart = Knots[FirstSpan];
        var domainEnd = Knots[LastSpan + 1];
        var sign = to >= from ? 1.0 : -1.0;
        var low = Math.Min(from, to);
        var high = Math.Max(from, to);
        var total = 0.0;
        if (low < domainStart)
        {
            var headEnd = Math.Min(high, domainStart);
            if (LengthInSpan(FirstSpan, LocalParameter(FirstSpan, low),
                    LocalParameter(FirstSpan, headEnd)) is not { } head)
            {
                error = "样条弧长积分产生无效数值。";
                return false;
            }
            total += Math.Abs(head);
        }
        if (high > domainEnd)
        {
            var tailStart = Math.Max(low, domainEnd);
            if (LengthInSpan(LastSpan, LocalParameter(LastSpan, tailStart),
                    LocalParameter(LastSpan, high)) is not { } tail)
            {
                error = "样条弧长积分产生无效数值。";
                return false;
            }
            total += Math.Abs(tail);
        }
        low = Math.Max(low, domainStart);
        high = Math.Min(high, domainEnd);
        for (var span = FirstSpan; span <= LastSpan && low < high; span++)
        {
            var lower = Knots[span];
            var upper = Knots[span + 1];
            if (upper <= lower || upper <= low) continue;
            if (lower >= high) break;
            var segmentLow = Math.Max(lower, low);
            var segmentHigh = Math.Min(upper, high);
            if (segmentHigh <= segmentLow) continue;
            if (LengthInSpan(span, LocalParameter(span, segmentLow), LocalParameter(span, segmentHigh)) is not { } part)
            {
                error = "样条弧长积分产生无效数值。";
                return false;
            }
            total += Math.Abs(part);
            low = segmentHigh;
        }
        if (low < high - 1e-9)
        {
            error = "样条弧长只覆盖了参数区间的一部分。";
            return false;
        }
        length = sign * total;
        return double.IsFinite(length) ? true : FailOut(out error, "样条弧长计算产生无效数值。");
    }

    private static bool FailOut(out string? error, string message)
    {
        error = message;
        return false;
    }

    /// <summary>包含 parameter 的跨度：backwards 为真时取参数下限严格小于 parameter 的那一段。</summary>
    private int SpanAt(double parameter, bool backwards)
    {
        var span = FirstSpan;
        for (var index = FirstSpan; index <= LastSpan; index++)
        {
            var lower = Knots[index];
            var upper = Knots[index + 1];
            if (upper <= lower) continue;
            if (backwards && lower < parameter) span = index;
            if (!backwards && lower <= parameter) span = index;
        }
        // 参数在有效域之外时使用边界跨度，实现解析延续。
        if (parameter < Knots[FirstSpan]) return FirstSpan;
        if (parameter > Knots[LastSpan + 1]) return LastSpan;
        return span;
    }

    private double SpanLength(int span) => Knots[span + 1] - Knots[span];

    private double LocalParameter(int span, double parameter) =>
        (parameter - Knots[span]) / SpanLength(span);

    /// <summary>齐次 de Casteljau；分母为零即有理样条极点，明确失败。</summary>
    private bool TryEvaluateSpan(int span, double tau, out PlanePoint point, out string? error)
    {
        point = default;
        error = null;
        if (!double.IsFinite(tau)) { error = "样条参数无效。"; return false; }
        var count = SpanControlPointCount;
        var x = new double[count];
        var y = new double[count];
        var w = new double[count];
        for (var index = 0; index < count; index++)
        {
            var control = ControlPoints[span - Degree + index];
            x[index] = control.X;
            y[index] = control.Y;
            w[index] = control.W;
        }
        for (var level = 1; level < count; level++)
        {
            for (var index = 0; index < count - level; index++)
            {
                x[index] += (x[index + 1] - x[index]) * tau;
                y[index] += (y[index + 1] - y[index]) * tau;
                w[index] += (w[index + 1] - w[index]) * tau;
            }
        }
        if (!double.IsFinite(w[0]) || Math.Abs(w[0]) <= 1e-12)
        {
            error = "有理样条分母过零，无法在该参数处求值。";
            return false;
        }
        point = new(x[0] / w[0], y[0] / w[0]);
        if (!double.IsFinite(point.U) || !double.IsFinite(point.V))
        {
            error = "样条求值产生无效坐标。";
            return false;
        }
        return true;
    }

    /// <summary>段内一阶、二阶导数（对局部参数 τ），按商的求导法则处理有理情形。</summary>
    private bool TryDerivatives(int span, double tau, out PlanePoint first, out PlanePoint second, out string? error)
    {
        first = default;
        second = default;
        error = null;
        if (!double.IsFinite(tau)) { error = "样条参数无效。"; return false; }
        var count = SpanControlPointCount;
        var x = new double[count];
        var y = new double[count];
        var w = new double[count];
        for (var index = 0; index < count; index++)
        {
            var control = ControlPoints[span - Degree + index];
            x[index] = control.X;
            y[index] = control.Y;
            w[index] = control.W;
        }
        if (!TryBezierAt(x, y, w, tau, out var nx, out var ny, out var nw, out error)) return false;
        if (!double.IsFinite(nw) || Math.Abs(nw) <= 1e-12) { error = "有理样条分母过零。"; return false; }
        var u = nx / nw;
        var v = ny / nw;
        var x1 = Differences(x);
        var y1 = Differences(y);
        var w1 = Differences(w);
        if (!TryBezierAt(x1, y1, w1, tau, out var n1x, out var n1y, out var n1w, out error)) return false;
        // 一次 Bézier 的齐次二阶导数恒为零，但有理曲线按商法则求得的二阶导数仍可能非零。
        var n2x = 0.0;
        var n2y = 0.0;
        var n2w = 0.0;
        if (Degree > 1 && !TryBezierAt(Differences(x1), Differences(y1), Differences(w1), tau,
                out n2x, out n2y, out n2w, out error)) return false;
        first = new((n1x - u * n1w) / nw, (n1y - v * n1w) / nw);
        second = new((n2x - 2 * first.U * n1w - u * n2w) / nw, (n2y - 2 * first.V * n1w - v * n2w) / nw);
        if (!double.IsFinite(first.U) || !double.IsFinite(first.V) ||
            !double.IsFinite(second.U) || !double.IsFinite(second.V))
        {
            error = "样条导数求值产生无效数值。";
            return false;
        }
        return true;
    }

    private static double[] Differences(double[] values)
    {
        var factor = values.Length - 1;
        var result = new double[factor];
        for (var index = 0; index < factor; index++) result[index] = factor * (values[index + 1] - values[index]);
        return result;
    }

    private static bool TryBezierAt(double[] x, double[] y, double[] w, double tau,
        out double resultX, out double resultY, out double resultW, out string? error)
    {
        error = null;
        resultX = resultY = resultW = 0;
        var count = x.Length;
        if (count == 0) { error = "样条导数阶数无效。"; return false; }
        var sx = (double[])x.Clone();
        var sy = (double[])y.Clone();
        var sw = (double[])w.Clone();
        for (var level = 1; level < count; level++)
        {
            for (var index = 0; index < count - level; index++)
            {
                sx[index] += (sx[index + 1] - sx[index]) * tau;
                sy[index] += (sy[index + 1] - sy[index]) * tau;
                sw[index] += (sw[index + 1] - sw[index]) * tau;
            }
        }
        resultX = sx[0];
        resultY = sy[0];
        resultW = sw[0];
        return true;
    }

    /// <summary>对局部参数 τ 的 |dP/dτ|；乘以跨度长度才是对全局参数的模长。</summary>
    private double? SlopeAt(int span, double tau)
    {
        if (!TryDerivatives(span, tau, out var first, out _, out _)) return null;
        var speed = Math.Sqrt(first.U * first.U + first.V * first.V);
        return double.IsFinite(speed) ? speed : null;
    }

    /// <summary>τ 区间的纸面弧长（mm，取绝对值）。∫|dP/dτ|dτ 与 ∫|dP/dt|dt 相等，无需再乘跨度长度。</summary>
    private double? LengthInSpan(int span, double from, double to)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to)) return null;
        var value = AdaptiveIntegral.Integrate(tau =>
        {
            if (!TryDerivatives(span, tau, out var first, out _, out _)) return double.NaN;
            return Math.Sqrt(first.U * first.U + first.V * first.V);
        }, Math.Min(from, to), Math.Max(from, to));
        return double.IsFinite(value) ? Math.Abs(value) : null;
    }

    private static bool Fail(out string? error, string message)
    {
        error = message;
        return false;
    }
}

/// <summary>样条笔划首段的几何来源：形状（可在所有采样点之间共享）加上来源说明。</summary>
public sealed record SplineCurve(SplineShape Shape, string Origin) : SourceCurve
{
    /// <summary>
    /// 取首段的引入几何：起点正好落在延长方向的节点上、且绘制侧跨度的解析延续足以独立延长
    /// distanceMm 时，归约为该单跨度多项式——域外延长、离散与弧长核对因此使用同一条曲线，
    /// 到达起点时的切向与首段一致。其余情形（跨度内部起笔，或内部节点处的多项式延长受限）
    /// 保持完整形状，延长沿真实曲线在有效域内跨跨度行走。
    /// </summary>
    internal SplineCurve ForLeadIn(double parameter, int direction, double distanceMm) =>
        Shape.StartsAtExtensionKnot(parameter, direction) && Shape.CanExtendAnalytically(parameter, direction, distanceMm)
            ? new(Shape.LeadInSpan(parameter, direction), Origin) : this;

    public override string Kind => "spline";
    public override string Describe() => $"样条 {Origin}";

    protected override string Canonical()
    {
        var text = new StringBuilder(Origin).Append(';').Append(Shape.Degree).Append(';');
        foreach (var knot in Shape.Knots) text.Append(knot.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        text.Append(';');
        foreach (var control in Shape.ControlPoints)
            text.Append(control.X.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(control.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                .Append(control.W.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        return text.ToString();
    }

    public override SourceCurve Scale(double scale, double offsetU, double offsetV)
    {
        var controls = new HomogeneousControlPoint[Shape.ControlPoints.Count];
        for (var index = 0; index < controls.Length; index++)
        {
            var control = Shape.ControlPoints[index];
            // 齐次坐标的仿射变换：X' = X·s + du·W，W 不变，因此缩放与平移仍然是对同一条曲线的变换。
            controls[index] = new(control.X * scale + offsetU * control.W, control.Y * scale + offsetV * control.W, control.W);
        }
        return new SplineCurve(new(controls, Shape.Knots, Shape.Degree), Origin);
    }

    public override bool TryEvaluate(double parameter, out PlanePoint point, out string? error) =>
        Shape.TryEvaluate(parameter, out point, out error);

    public override bool TryParameterAt(PlanePoint point, double toleranceMm, out double parameter, out string? error) =>
        Shape.TryParameterAt(point, toleranceMm, out parameter, out error);

    public override bool TryBackwardParameter(double parameter, int direction, double lengthMm,
        out double extended, out string? error) =>
        Shape.TryBackwardParameter(parameter, direction, lengthMm, out extended, out error);

    public override double? CurvatureRadius(double parameter) => Shape.CurvatureRadius(parameter);

    public override CurveCurvatureInterval CurvatureInterval(double from, double to) => Shape.CurvatureInterval(from, to);

    public override bool TryTangent(double parameter, out PlanePoint tangent, out string? error) =>
        Shape.TryTangent(parameter, out tangent, out error);

    /// <summary>输入样条的真实非光滑内部节点（曲线保真的真实接缝候选）。</summary>
    public bool IsNonSmoothInteriorKnot(double parameter) => Shape.IsNonSmoothInteriorKnot(parameter);

    public override bool IsPeriodicParameter => false;

    public override bool TryArcLengthBetween(double from, double to, out double length, out string? error) =>
        Shape.TryArcLengthBetween(from, to, out length, out error);
}

/// <summary>
/// 递归自适应 Simpson 积分：容差按区间量级缩放并逐层减半，用于椭圆与样条的弧长求解。
/// 被积函数返回 NaN（求值失败）时整体返回 NaN，由调用方按明确的失败路径拒绝。
/// </summary>
internal static class AdaptiveIntegral
{
    public static double Integrate(Func<double, double> integrand, double from, double to)
    {
        if (to <= from) return 0;
        var whole = Simpson(integrand, from, to);
        if (!double.IsFinite(whole)) return double.NaN;
        return Refine(integrand, from, to, whole, Math.Max(1e-11, Math.Abs(whole) * 1e-12), 0);
    }

    private static double Simpson(Func<double, double> integrand, double from, double to)
    {
        var mid = (from + to) / 2;
        return (to - from) / 6 * (integrand(from) + 4 * integrand(mid) + integrand(to));
    }

    private static double Refine(Func<double, double> integrand, double from, double to, double whole,
        double tolerance, int depth)
    {
        var mid = (from + to) / 2;
        var left = Simpson(integrand, from, mid);
        var right = Simpson(integrand, mid, to);
        if (!double.IsFinite(left) || !double.IsFinite(right)) return double.NaN;
        var delta = left + right - whole;
        if (depth >= 24 || Math.Abs(delta) <= 15 * tolerance) return left + right + delta / 15;
        return Refine(integrand, from, mid, left, tolerance / 2, depth + 1) +
            Refine(integrand, mid, to, right, tolerance / 2, depth + 1);
    }
}
