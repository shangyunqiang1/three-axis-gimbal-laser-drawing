using System.Reflection;

namespace LaserDrawing.App;

/// <summary>
/// 程序版本号的读取入口。唯一来源是仓库根的 Directory.Build.props &lt;Version&gt;：
/// 它写进程序集信息版本，界面与现场诊断都只读这里，避免版本号散落在代码里各写一份。
/// </summary>
internal static class ProductVersion
{
    private static readonly string Informational = Resolve();

    /// <summary>短版本，如 0.1.0；界面标题使用。</summary>
    public static string Short { get; } = Informational.Split('+')[0];

    /// <summary>完整信息版本，如 0.1.0+1a2b3c4（SDK 会附加提交号）。</summary>
    public static string Full { get; } = Informational;

    private static string Resolve()
    {
        var attribute = typeof(ProductVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(attribute) ? "未知版本" : attribute.Trim();
    }
}
