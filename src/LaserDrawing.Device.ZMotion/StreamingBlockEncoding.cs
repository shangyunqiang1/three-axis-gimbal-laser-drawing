using System.Globalization;
using System.Text;

namespace LaserDrawing.Device.ZMotion;

/// <summary>
/// 流式缓冲块的批量 ASCII 编码：把一条 MoveAbs/MoveAbsSp 及其 SP 速度参数写成与
/// ZAux_Direct_* 函数逐条下发时完全相同的 RTBasic 语句（zauxdll 内部即「sprintf + ZAux_DirectCommand」），
/// 再按字节/行数预算切成多次 ZAux_DirectCommand 下发，消除逐指令一次 TCP 往返的吞吐上限。
/// 门控转换（MOVE_OP/MOVE_DELAY）与局部加速度（MOVE_PARA）不进批量：它们在块内只有寥寥几条，
/// 保留 ZAux_Direct 单发以复用既有的逐条确认与错误归属。
/// </summary>
internal static class StreamingBlockEncoding
{
    /// <summary>单个批量串的最大行数。官方示例拼接上限为 1000 字符；行数上限进一步约束单次事务规模。</summary>
    public const int MaxChunkLines = 32;

    /// <summary>控制器命令通道按 \n 分隔逐条解析多行语句；每行必须自含完整语句。</summary>
    public const char LineSeparator = '\n';

    public static string BaseLine(IReadOnlyList<int> axes) =>
        $"BASE({string.Join(",", axes)})";

    public static string ForceSpeedLine(int axis, float value) =>
        $"FORCE_SPEED({axis})={FormatFloat(value)}";

    public static string StartMoveSpeedLine(int axis, float value) =>
        $"STARTMOVE_SPEED({axis})={FormatFloat(value)}";

    public static string EndMoveSpeedLine(int axis, float value) =>
        $"ENDMOVE_SPEED({axis})={FormatFloat(value)}";

    /// <summary>MOVEABS/MOVEABSSP：多轴插补，主轴为轴列表首轴（速度参数取主轴）；轴组由批量首行的 BASE 选定。</summary>
    public static string MoveLine(bool speedProfile, float[] positions) =>
        $"{(speedProfile ? "MOVEABSSP" : "MOVEABS")}({string.Join(",", positions.Select(FormatFloat))})";

    /// <summary>MOVE_PARA：缓冲式参数修改（局部降速的 ACCEL/DECEL 对），格式取自 zauxdll 的字面量。</summary>
    public static string MoveParaLine(uint baseAxis, string parameterName, uint axis, float value) =>
        $"MOVE_PARA({parameterName},{axis},{FormatFloat(value)}) axis({baseAxis})";

    /// <summary>编码一条批量串；行以 \n 结尾，与逐条 ZAux_DirectCommand 的解析顺序一致。</summary>
    public static string BuildChunk(IEnumerable<string> lines) =>
        string.Join(LineSeparator, lines) + LineSeparator;

    /// <summary>加入一行会否超出分块预算（字节含行分隔符）。</summary>
    public static bool ExceedsChunk(StringBuilder batch, string line, int byteBudget) =>
        batch.Length + line.Length + 1 > byteBudget;

    /// <summary>zauxdll 以 %f 六位小数渲染浮点参数；这里保持同样的精度与不变区域设置。</summary>
    public static string FormatFloat(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
