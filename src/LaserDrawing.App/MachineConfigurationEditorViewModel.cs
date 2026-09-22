using System.Windows.Input;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// Edits and saves the engineer-maintainable portion of machine.json: kinematics calibration,
/// laser TTL settings, bus-drive homing offsets and recipes. Other axis parameters stay owned by
/// the vendor RTSys tool and are only read back from the configuration file.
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
        _status = string.IsNullOrWhiteSpace(configurationPath) ? "未找到可编辑的 machine.json。" : "已加载 machine.json；除总线回零偏移外，轴参数由 RTSys 维护。";
        if (!string.IsNullOrWhiteSpace(configurationPath) && _textFileStore?.Exists(configurationPath) == true)
        {
            _sourceJson = _textFileStore.ReadAllText(configurationPath);
            if (_codec is not null) _draft = _codec.ReadDraft(_sourceJson);
        }

        ValidateCommand = new RelayCommand(_ => ValidateDraft());
        ValidateKinematicsCommand = new RelayCommand(_ => ValidateKinematicsDraft());
        SaveControllerEndpointCommand = new AsyncCommand(_ => SaveControllerEndpointAsync());
        SaveHomingOffsetsCommand = new AsyncCommand(_ => SaveHomingOffsetsAsync());
        SaveLaserConfigurationCommand = new AsyncCommand(_ => SaveLaserConfigurationAsync());
        SaveKinematicsCommand = new AsyncCommand(_ => SaveKinematicsAsync());
        SaveRecipesCommand = new AsyncCommand(_ => SaveRecipesAsync());
        ReloadCommand = new RelayCommand(_ => Reload());
    }

    public ICommand ValidateCommand { get; }
    public ICommand ValidateKinematicsCommand { get; }
    public ICommand SaveControllerEndpointCommand { get; }
    public ICommand SaveHomingOffsetsCommand { get; }
    public ICommand SaveLaserConfigurationCommand { get; }
    public ICommand SaveKinematicsCommand { get; }
    public ICommand SaveRecipesCommand { get; }
    public ICommand ReloadCommand { get; }

    public string ConfigurationPath => _configurationPath ?? "未配置";
    public string RecipeConfigurationPath => _recipeConfigurationStore?.Path ?? "未配置";
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_configurationPath);
    public bool CanEdit => IsAvailable && (_owner.IsEngineer || _owner.IsAdministrator);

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
            Status = "机器配置与 TTL 配置校验通过；保存 TTL 配置后重启软件生效。";
        }
        catch (Exception error) { Status = $"配置校验失败：{error.Message}"; }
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

    private async Task SaveControllerEndpointAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            sourceDraft.ControllerIp = Draft.ControllerIp;
            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;
            Draft = _codec.ReadDraft(updatedJson);

            try
            {
                await _coordinator.UpdateControllerEndpointAsync(Draft.ControllerIp, CancellationToken.None);
                Status = "控制器 IP 已保存；后续自动连接将使用新地址。未向控制器写入任何参数。";
            }
            catch (NotSupportedException)
            {
                Status = "控制器 IP 已保存；请重启软件后按新地址连接。未向控制器写入任何参数。";
            }
            catch (Exception applyError)
            {
                Status = $"控制器 IP 已保存，但当前运行未切换地址：{applyError.Message}。请重启软件后连接。";
            }

            _owner.ReportMessage(Status);
            await _owner.RecordAsync("ControllerEndpointSaved", $"已保存控制器 IP：{Draft.ControllerIp}；未向控制器写入任何参数。");
        }
        catch (Exception error) { Status = $"控制器 IP 未保存：{error.Message}"; }
    }

    private async Task SaveLaserConfigurationAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            sourceDraft.LaserOutput = Draft.LaserOutput;
            sourceDraft.LaserActiveHigh = Draft.LaserActiveHigh;
            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;

            string applyNote;
            try
            {
                await _coordinator.ApplyLaserConfigurationAsync(Draft.LaserOutput, Draft.LaserActiveHigh, CancellationToken.None);
                if (_owner.MachineConfiguration is { } current)
                    _owner.UpdateMachineConfiguration(current with { LaserOutput = Draft.LaserOutput, LaserActiveHigh = Draft.LaserActiveHigh });
                // The adapter only writes to hardware while a session is established; without one it just
                // updates the local options, so report that instead of claiming the change reached the controller.
                applyNote = HasEstablishedSession()
                    ? "已在控制器上即时生效"
                    : "控制器未连接，已更新本机运行配置，连接后按新配置输出";
            }
            catch (Exception applyError)
            {
                applyNote = $"已写入 machine.json，但即时生效被拒绝：{applyError.Message}";
            }

            Status = $"TTL 配置已保存，{applyNote}；未向控制器写入任何轴参数。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("LaserConfigurationSaved", $"已保存 TTL 配置：输出 {Draft.LaserOutput}；{applyNote}；未写入轴参数。");
        }
        catch (Exception error) { Status = $"TTL 配置未保存：{error.Message}"; }
    }

    private async Task SaveHomingOffsetsAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");
            if (Draft.Axes.Count != 3) throw new InvalidOperationException("机器配置必须包含 X/A/B 三轴回零参数。");

            var offsets = Draft.Axes.ToDictionary(
                axis => ParseAxis(axis.AxisName),
                axis => axis.HomingOffset);
            foreach (var (axis, offset) in offsets)
                if (!float.IsFinite(offset))
                    throw new InvalidOperationException($"{axis} 轴总线回零偏移必须是有效的有限数值。");

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            foreach (var sourceAxis in sourceDraft.Axes)
            {
                var edited = Draft.Axes.Single(axis => string.Equals(axis.AxisName, sourceAxis.AxisName, StringComparison.OrdinalIgnoreCase));
                sourceAxis.HomingOffset = edited.HomingOffset;
            }

            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;
            Draft = _codec.ReadDraft(updatedJson);

            string applyNote;
            try
            {
                await _coordinator.ApplyHomingOffsetsAsync(offsets, CancellationToken.None);
                applyNote = "已更新当前运行配置，下次回零将先写入驱动器并读回确认";
            }
            catch (Exception applyError)
            {
                applyNote = $"当前运行未更新：{applyError.Message}";
            }

            Status = $"X/A/B 总线回零偏移已保存到 machine.json；{applyNote}。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("HomingOffsetsSaved",
                $"总线回零偏移：X={offsets[EngineeringAxis.X]:R}, A={offsets[EngineeringAxis.A]:R}, B={offsets[EngineeringAxis.B]:R}；{applyNote}。");
        }
        catch (Exception error) { Status = $"总线回零偏移未保存：{error.Message}"; }
    }

    private static EngineeringAxis ParseAxis(string axisName) => axisName.ToUpperInvariant() switch
    {
        "X" => EngineeringAxis.X,
        "A" => EngineeringAxis.A,
        "B" => EngineeringAxis.B,
        _ => throw new InvalidOperationException($"未知轴名称：{axisName}")
    };

    /// <summary>
    /// Whether the controller session is believed established. Offline, Unknown and the transient
    /// ConnectedUnverified all mean no session, which is exactly when the device adapter skips hardware writes.
    /// </summary>
    private bool HasEstablishedSession() =>
        _coordinator.State is not (JobState.Offline or JobState.ConnectedUnverified or JobState.Unknown);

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
}
