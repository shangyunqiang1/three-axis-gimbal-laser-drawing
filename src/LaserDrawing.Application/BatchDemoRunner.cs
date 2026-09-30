using LaserDrawing.Domain;

namespace LaserDrawing.Application;

/// <summary>
/// One image in a batch demo. The artwork is planned and preflighted fresh for every pass.
/// <para>
/// <see cref="AllowsXAxisMotion"/> is false for an image that must be drawn without X movement (the built-in
/// 固定 X logo). A batch shares one reciprocation setting, so the constraint is carried per image and applied by
/// <see cref="ReciprocationFor"/> — otherwise a playlist would sweep X across a pattern that forbids it.
/// </para>
/// </summary>
public sealed record BatchDemoItem(string Name, ArtworkDocument Artwork, bool AllowsXAxisMotion = true)
{
    /// <summary>
    /// 本张图实际使用的往返设置：图案不允许 X 轴动作时一律固定 X，其余图片沿用同一份批量设置。
    /// 批量预检与批量执行都走这一个入口，因此「预检说会往返、执行时却固定 X」这类分叉不会出现。
    /// </summary>
    public XReciprocationSettings? ReciprocationFor(XReciprocationSettings? requested) =>
        requested is null || AllowsXAxisMotion
            ? requested
            : XReciprocationSettings.FixedX(requested.PrioritizeDrawingSpeed, requested.LocalDynamicSlowdown);
}

/// <summary>
/// The paper setup, recipe and X reciprocation settings are shared by the whole list; only the laser-off
/// dwell varies per gap. The frozen settings are the task snapshot every image of the batch plays.
/// </summary>
public sealed record BatchDemoSettings(PaperSetup Setup, Recipe Recipe, bool Loop, TimeSpan DwellBetweenImages,
    XReciprocationSettings? XReciprocation = null);

/// <summary>
/// Batch progress snapshot. <see cref="CurrentIndex"/> is the playing image's zero-based position in the
/// playlist (−1 before the first image starts), so the shell can mark the playlist slot and swap the preview.
/// </summary>
public sealed record BatchDemoProgress(int CompletedImages, int TotalImages, string CurrentName, string Status, int CurrentIndex = -1);

/// <summary><see cref="CompletedAll"/> is false when the batch stopped early, with the reason in <see cref="Status"/>.</summary>
public sealed record BatchDemoResult(bool CompletedAll, string Status);

/// <summary>
/// Plays a list of images one after another, each with its own plan and read-only preflight, optionally
/// repeating the whole list forever. A failure stops the entire batch instead of skipping to the next
/// image, and every exit path leaves the controller stopped.
/// </summary>
public sealed class BatchDemoRunner : IAsyncDisposable
{
    private readonly JobPreparationService _preparation;
    private readonly JobCoordinator _coordinator;
    private readonly TimeSpan _pollInterval;
    private readonly object _sync = new();
    private CancellationTokenSource? _stopping;
    private volatile bool _isRunning;

    public BatchDemoRunner(JobPreparationService preparation, JobCoordinator coordinator, TimeSpan? completionPollInterval = null)
    {
        _preparation = preparation;
        _coordinator = coordinator;
        _pollInterval = completionPollInterval ?? TimeSpan.FromMilliseconds(100);
        if (_pollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(completionPollInterval));
    }

    /// <summary>Raised for every state change of the batch; the shell marshals it to the UI thread.</summary>
    public event EventHandler<BatchDemoProgress>? Progress;

    public bool IsRunning => _isRunning;

    /// <summary>Cancels the current pass and stops the running job. Safe to call when nothing is playing.</summary>
    public void RequestStop()
    {
        CancellationTokenSource? stopping;
        lock (_sync) stopping = _stopping;
        try { stopping?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public async Task<BatchDemoResult> RunAsync(IReadOnlyList<BatchDemoItem> items, BatchDemoSettings settings, CancellationToken cancellationToken)
    {
        if (items.Count == 0) return new(false, "播放清单为空。");
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_sync)
        {
            if (_isRunning) return new(false, "批量演示已在运行。");
            _stopping = stopping;
            _isRunning = true;
        }

        _coordinator.EnterBatchDemo();
        try
        {
            var completed = 0;
            while (true)
            {
                for (var index = 0; index < items.Count; index++)
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    var item = items[index];
                    Report(completed, items.Count, item.Name, $"正在准备：{item.Name}", index);

                    JobPreparationResult prepared;
                    try
                    {
                        prepared = await _preparation.PrepareAndCheckAsync(item.Artwork, settings.Setup, settings.Recipe,
                                item.ReciprocationFor(settings.XReciprocation), stopping.Token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        return Failed(completed, items.Count, item.Name, $"“{item.Name}”规划失败：{error.Message}", index);
                    }

                    stopping.Token.ThrowIfCancellationRequested();
                    if (!prepared.Preflight.Passed)
                        return Failed(completed, items.Count, item.Name,
                            $"“{item.Name}”预检未通过：{prepared.Preflight.Failures.FirstOrDefault() ?? "请检查参数"}", index);

                    var started = await _coordinator.StartAsync(settings.Setup, settings.Recipe, prepared.Prepared.Plan, stopping.Token).ConfigureAwait(false);
                    if (!started.Passed)
                        return Failed(completed, items.Count, item.Name,
                            $"“{item.Name}”无法启动：{started.Failures.FirstOrDefault() ?? "状态不满足"}", index);

                    Report(completed, items.Count, item.Name,
                        $"正在绘制：{item.Name} · {prepared.Prepared.Plan.ExecutionPointCount} 个实际轨迹点", index);
                    var abnormal = await WaitForCompletionAsync(stopping.Token).ConfigureAwait(false);
                    if (abnormal is not null) return Failed(completed, items.Count, item.Name, abnormal, index);

                    completed++;
                    Report(completed, items.Count, item.Name, $"已完成：{item.Name}", index);

                    var isLastOfList = index == items.Count - 1;
                    if ((!isLastOfList || settings.Loop) && settings.DwellBetweenImages > TimeSpan.Zero)
                    {
                        Report(completed, items.Count, item.Name, $"间隔 {settings.DwellBetweenImages.TotalSeconds:F0} 秒后继续", index);
                        await Task.Delay(settings.DwellBetweenImages, stopping.Token).ConfigureAwait(false);
                    }
                }
                if (!settings.Loop) break;
            }
            return new(true, $"批量演示完成：{completed} 张图。");
        }
        catch (OperationCanceledException)
        {
            return new(false, "批量演示已停止。");
        }
        finally
        {
            // Whatever the exit path, never leave the controller running a job.
            try { await _coordinator.StopAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Batch stop was not confirmed: {0}", error.Message); }
            _coordinator.ExitBatchDemo();
            lock (_sync)
            {
                _isRunning = false;
                _stopping = null;
            }
        }
    }

    /// <summary>Returns null once the job reached Completed, otherwise the reason the batch must stop.</summary>
    private async Task<string?> WaitForCompletionAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            switch (_coordinator.State)
            {
                case JobState.Completed: return null;
                case JobState.Ready: return "演示已被手动停止。";
                // Stopping keeps being observed until the operator's stop readback settles the state;
                // the runner's own cancellation is what ends this wait on a requested stop.
                case JobState.Running:
                case JobState.Preloading:
                case JobState.Stopping:
                    break;
                default:
                    return _coordinator.LastExecutionError ?? $"作业意外中止：{_coordinator.State}。";
            }
        }
        return null;
    }

    private BatchDemoResult Failed(int completed, int total, string name, string status, int currentIndex = -1)
    {
        OnProgress(new BatchDemoProgress(completed, total, name, status, currentIndex));
        return new(false, status);
    }

    private void Report(int completed, int total, string name, string status, int currentIndex = -1) =>
        OnProgress(new BatchDemoProgress(completed, total, name, status, currentIndex));

    private void OnProgress(BatchDemoProgress progress) => Progress?.Invoke(this, progress);

    public ValueTask DisposeAsync()
    {
        RequestStop();
        return ValueTask.CompletedTask;
    }
}
