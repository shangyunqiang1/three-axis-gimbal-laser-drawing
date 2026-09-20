using LaserDrawing.Application;

namespace LaserDrawing.App;

/// <summary>Presentation text for persisted run records; stored event codes and UTC timestamps stay unchanged.</summary>
public sealed class RunRecordDisplay
{
    private readonly RunRecord _record;

    public RunRecordDisplay(RunRecord record) => _record = record;

    public string EventLabel => _record.EventType switch
    {
        "RoleLogin" => "角色登录",
        "RoleLoginBypassed" => "角色登录（配置免登录）",
        "PasswordChanged" => "密码修改",
        "Connected" => "控制器连接",
        "AutoConnected" => "控制器自动连接",
        "Started" => "作业启动",
        "StartRejected" => "启动被拒绝",
        "StartFailed" => "启动失败",
        "Paused" => "作业暂停",
        "PauseUnconfirmed" => "暂停未确认",
        "PauseFailed" => "暂停失败",
        "Stopped" => "作业停止",
        "StopUnconfirmed" => "停止未确认",
        "StopFailed" => "停止失败",
        "HomingStarted" => "轴回零启动",
        "HomingRejected" => "轴回零被拒绝",
        "AxisProfileApplied" => "轴参数已应用",
        "AxisProfileRejected" => "轴参数被拒绝",
        "JogStarted" => "点动启动（按住）",
        "JogStopped" => "点动已停止",
        "JogLimitReached" => "点动到达限值",
        "JogRejected" => "点动被拒绝",
        "PositioningStarted" => "定位启动（按住）",
        "PositioningStopped" => "定位已停止",
        "PositioningReached" => "定位已完成",
        "HoldMotionRejected" => "按住动作被拒绝",
        "HoldMotionStopFailed" => "按住动作停止失败",
        "EngineeringAxisStopped" => "工程轴停止",
        "EngineeringAxisStopFailed" => "工程轴停止失败",
        "ManualLaserArmed" => "手动激光已确认",
        "ManualLaserStarted" => "激光输出开启",
        "ManualLaserRejected" => "激光输出开启失败",
        "ManualLaserStopped" => "激光输出关闭",
        "ManualLaserStopFailed" => "激光输出关闭失败",
        "MachineConfigurationSaved" => "机器配置已保存",
        "MachineConfigurationApplied" => "机器配置已应用",
        "LaserConfigurationSaved" => "TTL 配置已保存",
        "KinematicsCalibrationSaved" => "机构标定已保存",
        "RecipesSaved" => "工艺配方已保存",
        "CustomPatternSaved" => "自定义图案已保存",
        "CustomPatternDeleted" => "自定义图案已删除",
        "BatchStarted" => "批量演示已启动",
        "BatchImageCompleted" => "批量演示单图完成",
        "BatchCompleted" => "批量演示已完成",
        "BatchStopped" => "批量演示已停止",
        "DiagnosticExported" => "诊断包已导出",
        "HistoryBackup" => "运行记录已备份",
        _ => _record.EventType
    };

    public string Summary => _record.Summary;
    public string LocalTimeText => $"本地时间 {_record.OccurredAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}";

    public override string ToString() => $"{EventLabel}，{LocalTimeText}，{Summary}";
}
