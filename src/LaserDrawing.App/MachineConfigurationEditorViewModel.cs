using System.Windows.Input;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// Edits and saves the engineer-maintainable portion of machine.json. Online application uses
/// the coordinator's separate fresh safe-state gate.
/// </summary>
public sealed class MachineConfigurationEditorViewModel : ObservableViewModel
{
    private readonly MainWindowViewModel _owner;
    private readonly JobCoordinator _coordinator;
    private readonly string? _configurationPath;
    private readonly ITextFileStore? _textFileStore;
    private readonly IMachineConfigurationCodec? _codec;
    private readonly IRecipeConfigurationStore? _recipeConfigurationStore;
    private string _sourceJson = "";
    private MachineConfigurationDraft _draft = new();
    private string _status;

    public MachineConfigurationEditorViewModel(MainWindowViewModel owner, JobCoordinator coordinator, string? configurationPath, ITextFileStore? textFileStore, IMachineConfigurationCodec? codec, IRecipeConfigurationStore? recipeConfigurationStore)
    {
        _owner = owner;
        _coordinator = coordinator;
        _configurationPath = configurationPath;
        _textFileStore = textFileStore;
        _codec = codec;
        _recipeConfigurationStore = recipeConfigurationStore;
        _status = string.IsNullOrWhiteSpace(configurationPath) ? "未找到可编辑的 machine.json。" : "连接真实控制器后，可在三轴静止且缓存为空时在线应用。";
        if (!string.IsNullOrWhiteSpace(configurationPath) && _textFileStore?.Exists(configurationPath) == true)
        {
            _sourceJson = _textFileStore.ReadAllText(configurationPath);
            if (_codec is not null) _draft = _codec.ReadDraft(_sourceJson);
        }

        ValidateCommand = new RelayCommand(_ => ValidateDraft());
        ValidateKinematicsCommand = new RelayCommand(_ => ValidateKinematicsDraft());
        SaveCommand = new AsyncCommand(_ => SaveAndApplyAsync());
        SaveKinematicsCommand = new AsyncCommand(_ => SaveKinematicsAsync());
        SaveRecipesCommand = new AsyncCommand(_ => SaveRecipesAsync());
        ReloadCommand = new RelayCommand(_ => Reload());
    }

    public ICommand ValidateCommand { get; }
    public ICommand ValidateKinematicsCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveKinematicsCommand { get; }
    public ICommand SaveRecipesCommand { get; }
    public ICommand ReloadCommand { get; }

    public string ConfigurationPath => _configurationPath ?? "未配置";
    public string RecipeConfigurationPath => _recipeConfigurationStore?.Path ?? "未配置";
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_configurationPath);
    public bool CanEdit => IsAvailable && (_owner.IsEngineer || _owner.IsAdministrator);

    // ECI3428 has four local motion axes, 26 digital inputs (24 general + 2 high-speed),
    // and 18 outputs (16 general + 2 high-speed). These lists make known local endpoints
    // selectable instead of relying on error-prone free-form numeric entry.
    public IReadOnlyList<IntConfigurationChoice> AxisChoices { get; } =
        Enumerable.Range(0, 4).Select(value => new IntConfigurationChoice(value, $"轴 {value}")).ToArray();

    public IReadOnlyList<IntConfigurationChoice> InputChoices { get; } =
        [new(-1, "未映射 (-1)"), .. Enumerable.Range(0, 26).Select(value => new IntConfigurationChoice(value, $"IN{value}"))];

    public IReadOnlyList<IntConfigurationChoice> OutputChoices { get; } =
        Enumerable.Range(0, 18).Select(value => new IntConfigurationChoice(value, $"OUT{value}")).ToArray();

    public IReadOnlyList<IntConfigurationChoice> ControllerHomingModeChoices { get; } =
    [
        new(0, "0 — 清除轴故障（非回零）"),
        new(1, "1 — 正向找 Z 相"), new(2, "2 — 反向找 Z 相"),
        new(3, "3 — 正向原点开关精找"), new(4, "4 — 反向原点开关精找"),
        new(5, "5 — 正向原点开关 + Z 相"), new(6, "6 — 反向原点开关 + Z 相"),
        new(8, "8 — 正向原点开关"), new(9, "9 — 反向原点开关"),
        new(13, "13 — 正向限位反找原点"), new(14, "14 — 反向限位反找原点")
    ];

    public IReadOnlyList<IntConfigurationChoice> DriveHomingModeChoices { get; } = CreateDriveHomingModeChoices();

    public IReadOnlyList<IntConfigurationChoice> JogStopModeChoices { get; } =
    [
        new(0, "0 — 取消当前运动"), new(1, "1 — 仅取消缓冲运动"),
        new(2, "2 — 取消当前与缓冲运动"), new(3, "3 — 立即中断脉冲")
    ];

    public IReadOnlyList<BoolConfigurationChoice> DriveHomingChoices { get; } =
    [new(false, "控制器回零"), new(true, "驱动器回零")];

    public IReadOnlyList<BoolConfigurationChoice> LaserPolarityChoices { get; } =
    [new(true, "高电平有效"), new(false, "低电平有效")];

    public MachineConfigurationDraft Draft
    {
        get => _draft;
        private set => Set(ref _draft, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(CanEdit));
    }

    private void Reload()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");
            _sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            Draft = _codec.ReadDraft(_sourceJson);
            Status = "已从磁盘重新加载配置草稿。";
        }
        catch (Exception error) { Status = $"无法重新加载：{error.Message}"; }
    }

    private void ValidateDraft()
    {
        try
        {
            _owner.RequireEngineerAccess();
            ParseAndValidate();
            Status = "配置校验通过。可在安全状态下保存并在线应用，无需重启软件。";
        }
        catch (Exception error) { Status = $"配置校验失败：{error.Message}"; }
    }

    private async Task SaveAndApplyAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            ParseAndValidate();
            _textFileStore.WriteAllTextAtomically(_configurationPath!, _sourceJson);

            try
            {
                var applied = await _coordinator.ApplyMachineConfigurationAsync(_sourceJson, CancellationToken.None);
                var profiles = applied.AppliedAxisProfiles == 0
                    ? "未发现轴驱动参数，未向控制器写入轴参数。"
                    : $"已写入 {applied.AppliedAxisProfiles} 个轴驱动参数。";
                var connection = applied.Reconnected ? "控制器 IP 已安全重连。" : "控制器连接保持不变。";
                Status = $"配置已保存并在线应用，无需重启软件。{connection}{profiles}";
                _owner.ReportMessage(Status);
                await _owner.RecordAsync("MachineConfigurationApplied", $"已在线应用机器配置：{_configurationPath}");
            }
            catch (Exception error)
            {
                Status = $"配置已保存到 machine.json；未在线应用：{error.Message}";
                _owner.ReportMessage(Status);
                await _owner.RecordAsync("MachineConfigurationSaved", $"已保存机器配置：{_configurationPath}；在线应用未完成。");
            }
        }
        catch (Exception error) { Status = $"配置未保存：{error.Message}"; }
    }

    private async Task SaveRecipesAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (_recipeConfigurationStore is null) throw new InvalidOperationException("当前运行未配置配方文件存储。");
            var configuration = _owner.Operator.CreateRecipeConfiguration();
            _recipeConfigurationStore.Save(configuration);
            Status = $"三种工艺配方已保存到 recipes.json；当前选择：{configuration.SelectedRecipeName}。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("RecipesSaved", $"已保存三种工艺配方：当前选择 {configuration.SelectedRecipeName}。");
        }
        catch (Exception error) { Status = $"工艺配方未保存：{error.Message}"; }
    }
    private void ValidateKinematicsDraft()
    {
        try
        {
            _owner.RequireEngineerAccess();
            ValidateKinematicsFields();
            Status = "机构标定校验通过，可保存并用于后续预检。";
        }
        catch (Exception error) { Status = $"机构标定校验失败：{error.Message}"; }
    }

    private async Task SaveKinematicsAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            ValidateKinematicsFields();
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");

            _sourceJson = _codec.ApplyDraft(_sourceJson, Draft);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, _sourceJson);
            var calibration = Draft.Kinematics.ToCalibration();
            _owner.Operator.UpdateKinematics(calibration);
            Status = "机构标定已保存，并已重新加载用于后续预检和轨迹规划。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("KinematicsCalibrationSaved", $"已保存机构标定：{calibration.Version}");
        }
        catch (Exception error) { Status = $"机构标定未保存：{error.Message}"; }
    }

    private void ParseAndValidate()
    {
        if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");
        var updatedJson = _codec.ApplyDraft(_sourceJson, Draft);
        _codec.Validate(updatedJson);
        _sourceJson = updatedJson;
    }

    private void ValidateKinematicsFields()
    {
        var calibration = Draft.Kinematics.ToCalibration();
        calibration.Validate();
    }

    private static IReadOnlyList<IntConfigurationChoice> CreateDriveHomingModeChoices()
    {
        var choices = new List<IntConfigurationChoice>
        {
            new(-3, "-3 — 就近回零：电机 Z 信号为原点"),
            new(-2, "-2 — 正向：正限位减速，电机 Z 为原点"),
            new(-1, "-1 — 反向：负限位减速，电机 Z 为原点"),
            new(1, "1 — 反向：负限位下降沿后找 Z"), new(2, "2 — 正向：正限位下降沿后找 Z"),
            new(3, "3 — 正向：原点开关下降沿后找 Z"), new(4, "4 — 反向：原点开关上升沿后找 Z"),
            new(5, "5 — 反向：原点开关上升沿后找 Z"), new(6, "6 — 正向：原点开关上升沿后找 Z"),
            new(7, "7 — 正向：原点开关下降沿后找 Z"), new(8, "8 — 正向：原点开关上升沿后找 Z"),
            new(9, "9 — 正向：原点开关另一侧上升沿后找 Z"), new(10, "10 — 正向：原点开关另一侧下降沿后找 Z"),
            new(11, "11 — 正向：原点开关另一侧上升沿后找 Z"), new(12, "12 — 反向：原点开关另一侧下降沿后找 Z"),
            new(13, "13 — 反向：原点开关另一侧上升沿后找 Z"), new(14, "14 — 反向：原点开关同侧下降沿后找 Z")
        };

        foreach (var mode in Enumerable.Range(1, 14))
            choices.Add(new(mode + 16, $"{mode + 16} — 对应模式 {mode}，减速点与原点重合"));

        choices.AddRange([
            new(33, "33 — 反向回零：电机 Z 信号为原点"),
            new(34, "34 — 正向回零：电机 Z 信号为原点"),
            new(35, "35 — 以当前位置为原点")]);
        return choices;
    }
}

public sealed record IntConfigurationChoice(int Value, string Label);
public sealed record BoolConfigurationChoice(bool Value, string Label);
