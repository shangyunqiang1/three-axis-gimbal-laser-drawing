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
        SaveJogDirectionsCommand = new AsyncCommand(_ => SaveJogDirectionsAsync());
        SaveLaserConfigurationCommand = new AsyncCommand(_ => SaveLaserConfigurationAsync());
        SavePackingPositionCommand = new AsyncCommand(_ => SavePackingPositionAsync());
        SaveKinematicsCommand = new AsyncCommand(_ => SaveKinematicsAsync());
        SaveRecipesCommand = new AsyncCommand(_ => SaveRecipesAsync());
        ReloadCommand = new RelayCommand(_ => Reload());
    }

    public ICommand ValidateCommand { get; }
    public ICommand ValidateKinematicsCommand { get; }
    public ICommand SaveControllerEndpointCommand { get; }
    public ICommand SaveHomingOffsetsCommand { get; }
    public ICommand SaveJogDirectionsCommand { get; }
    public ICommand SaveLaserConfigurationCommand { get; }
    public ICommand SavePackingPositionCommand { get; }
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
            Status = $"三种工艺配方已保存到 recipes.json；当前选择：{configuration.SelectedRecipeName}；尖角保真：{(configuration.PreserveCorners ? "开启" : "关闭")}（最小直线 {_owner.Operator.CornerFidelityMinLineLength} mm，转角范围 {_owner.Operator.CornerStopMinAngle}～{_owner.Operator.CornerStopMaxAngle}°）；曲线保真：{(configuration.EffectivePreserveCurves ? "开启" : "关闭")}（接缝范围 {_owner.Operator.CurveJoinStopMinAngle}～{_owner.Operator.CurveJoinStopMaxAngle}°）；直线／曲线切换零速：{(configuration.StopAtLineCurveTransition ? "开启" : "关闭")}；自动调整 X 往返：{(configuration.PrioritizeDrawingSpeed ? "开启" : "关闭")}；轴动态局部降速：{(configuration.LocalDynamicSlowdown ? "开启" : "关闭")}。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("RecipesSaved", $"已保存三种工艺配方：当前选择 {configuration.SelectedRecipeName}；自动调整 X 往返 {configuration.PrioritizeDrawingSpeed}；轴动态局部降速 {configuration.LocalDynamicSlowdown}；尖角保真 {configuration.PreserveCorners}（最小直线 {_owner.Operator.CornerFidelityMinLineLength} mm，转角范围 {_owner.Operator.CornerStopMinAngle}～{_owner.Operator.CornerStopMaxAngle}°）；曲线保真 {configuration.EffectivePreserveCurves}（接缝范围 {_owner.Operator.CurveJoinStopMinAngle}～{_owner.Operator.CurveJoinStopMaxAngle}°）；直线／曲线切换零速 {configuration.StopAtLineCurveTransition}。");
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
            ValidateLaserDelay("开光等待时间", Draft.LaserOnDelayMs);
            ValidateLaserDelay("关光等待时间", Draft.LaserOffDelayMs);

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            sourceDraft.LaserOutput = Draft.LaserOutput;
            sourceDraft.LaserActiveHigh = Draft.LaserActiveHigh;
            sourceDraft.LaserOnDelayMs = Draft.LaserOnDelayMs;
            sourceDraft.LaserOffDelayMs = Draft.LaserOffDelayMs;
            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;

            string applyNote;
            try
            {
                await _coordinator.ApplyLaserConfigurationAsync(Draft.LaserOutput, Draft.LaserActiveHigh,
                    Draft.LaserOnDelayMs, Draft.LaserOffDelayMs, CancellationToken.None);
                if (_owner.MachineConfiguration is { } current)
                    _owner.UpdateMachineConfiguration(current with
                    {
                        LaserOutput = Draft.LaserOutput,
                        LaserActiveHigh = Draft.LaserActiveHigh,
                        LaserOnDelayMs = Draft.LaserOnDelayMs,
                        LaserOffDelayMs = Draft.LaserOffDelayMs
                    });
                // The adapter only writes to hardware while a session is established; without one it just
                // updates the local options, so report that instead of claiming the change reached the controller.
                // 等待参数从不写入控制器：它只更新本机规划输入，随下一次预检进入计划。
                applyNote = HasEstablishedSession()
                    ? "TTL 已在控制器上即时生效；等待参数已更新本机配置，将在下一次预检规划时生效"
                    : "控制器未连接，已更新本机运行配置：连接后按新配置输出，等待参数在下一次预检规划时生效";
            }
            catch (Exception applyError)
            {
                applyNote = $"已写入 machine.json，但即时生效被拒绝：{applyError.Message}。等待参数将在重启软件或下次成功应用后生效";
            }

            Status = $"TTL 与激光等待参数已保存，{applyNote}；未向控制器写入任何轴参数。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("LaserConfigurationSaved",
                $"已保存 TTL 配置：输出 {Draft.LaserOutput}；开光等待 {Draft.LaserOnDelayMs} ms；关光等待 {Draft.LaserOffDelayMs} ms；{applyNote}；未写入轴参数。");
        }
        catch (Exception error) { Status = $"TTL 配置未保存：{error.Message}"; }
    }

    private static void ValidateLaserDelay(string name, int milliseconds)
    {
        if (milliseconds is < 0 or > Recipe.MaxLaserDelayMs)
            throw new InvalidOperationException($"{name}必须为 0～{Recipe.MaxLaserDelayMs} 之间的整数毫秒。");
    }

    /// <summary>
    /// Saves the packing position (X/A/B) to machine.json and refreshes the running summary, so the operator's
    /// 「到打包位置」 action uses the new pose without a restart. The values are upper-computer targets only:
    /// nothing is written to the controller, and the coordinator re-checks homing and soft limits at motion time.
    /// </summary>
    private async Task SavePackingPositionAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");
            var (x, a, b) = ValidatePackingPosition();

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            sourceDraft.PackingPositionX = x;
            sourceDraft.PackingPositionA = a;
            sourceDraft.PackingPositionB = b;
            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;
            Draft = _codec.ReadDraft(updatedJson);

            if (_owner.MachineConfiguration is { } current)
                _owner.UpdateMachineConfiguration(current with
                {
                    PackingPositionX = x,
                    PackingPositionA = a,
                    PackingPositionB = b
                });

            Status = $"打包位置已保存：X {x:F2} mm · A {a:F2}° · B {b:F2}°；操作员页「到打包位置」按新位置执行。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("PackingPositionSaved",
                $"已保存打包位置：X={x:R} mm，A={a:R}°，B={b:R}°；未向控制器写入任何参数。");
        }
        catch (Exception error) { Status = $"打包位置未保存：{error.Message}"; }
    }

    private (double X, double A, double B) ValidatePackingPosition()
    {
        if (Draft.PackingPositionX is not { } x || Draft.PackingPositionA is not { } a || Draft.PackingPositionB is not { } b)
            throw new InvalidOperationException("打包位置需要同时填写 X（mm）、A（°）、B（°）三个分量。");
        if (!double.IsFinite(x) || !double.IsFinite(a) || !double.IsFinite(b))
            throw new InvalidOperationException("打包位置的三个分量都必须是有效的有限数值。");
        return (x, a, b);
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

    /// <summary>
    /// Saves the per-axis JOG direction mapping. Unlike the drive parameters this value belongs to the upper
    /// computer — it only decides which way one press of JOG+/JOG− travels — so the editor may write it, and the
    /// running session is updated in place so the operator can press the button and check the direction at once.
    /// </summary>
    private async Task SaveJogDirectionsAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!IsAvailable) throw new InvalidOperationException("未找到 machine.json。");
            if (_textFileStore is null) throw new InvalidOperationException("当前运行未配置机器文件存储。");
            if (_codec is null) throw new InvalidOperationException("当前运行未配置机器参数编解码器。");
            if (Draft.Axes.Count != 3) throw new InvalidOperationException("机器配置必须包含 X/A/B 三轴点动参数。");

            var inverted = Draft.Axes.ToDictionary(axis => ParseAxis(axis.AxisName), axis => axis.JogDirectionInverted);

            var sourceJson = _textFileStore.ReadAllText(_configurationPath!);
            var sourceDraft = _codec.ReadDraft(sourceJson);
            foreach (var sourceAxis in sourceDraft.Axes)
            {
                var edited = Draft.Axes.Single(axis => string.Equals(axis.AxisName, sourceAxis.AxisName, StringComparison.OrdinalIgnoreCase));
                sourceAxis.JogDirectionInverted = edited.JogDirectionInverted;
            }

            var updatedJson = _codec.ApplyDraft(sourceJson, sourceDraft);
            _codec.Validate(updatedJson);
            _textFileStore.WriteAllTextAtomically(_configurationPath!, updatedJson);
            _sourceJson = updatedJson;
            Draft = _codec.ReadDraft(updatedJson);

            string applyNote;
            try
            {
                await _coordinator.ApplyJogDirectionsAsync(inverted, CancellationToken.None);
                // The direction caption on the manual page reads the running mapping, so it has to be re-read here.
                _owner.Engineer.Refresh();
                applyNote = "已在当前运行中生效，可直接按住 JOG 验证方向";
            }
            catch (Exception applyError)
            {
                applyNote = $"当前运行未更新：{applyError.Message}";
            }

            Status = $"三轴点动方向已保存到 machine.json（{DescribeJogDirections(inverted)}）；{applyNote}；未向控制器写入任何轴参数。";
            _owner.ReportMessage(Status);
            await _owner.RecordAsync("JogDirectionsSaved",
                $"点动方向：{DescribeJogDirections(inverted)}；{applyNote}。");
        }
        catch (Exception error) { Status = $"点动方向未保存：{error.Message}"; }
    }

    internal static string DescribeJogDirections(IReadOnlyDictionary<EngineeringAxis, bool> inverted) =>
        string.Join(" · ", new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B }
            .Select(axis => $"{axis} 轴 JOG+ {(inverted.TryGetValue(axis, out var flip) && flip ? "坐标减小" : "坐标增大")}"));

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
