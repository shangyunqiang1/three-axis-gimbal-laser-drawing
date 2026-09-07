using System.Collections.Concurrent;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class ImportLifecycleTests
{
    [Fact]
    public async Task Starting_import_revokes_old_plan_and_prevents_prechecking_old_artwork()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var importer = new ControlledImporter();
        var vm = Create(coordinator, importer);
        await ((AsyncCommand)vm.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.CanStart);
        var import = vm.ImportCadAsync("new.dxf");
        Assert.False(vm.CanStart);
        Assert.True(vm.IsImporting);
        await ((AsyncCommand)vm.PrecheckCommand).ExecuteAsync();
        Assert.False(vm.CanStart);
        Assert.Contains("正在导入", Assert.Single(vm.Failures));
        (await importer.WaitFor("new.dxf")).Result.SetResult(Document("new.dxf"));
        await import;
        Assert.False(vm.IsImporting);
        Assert.False(vm.HasPrechecked);
        Assert.Equal("new.dxf", vm.DrawingName);
    }

    [Fact]
    public async Task Older_import_finishing_last_cannot_overwrite_latest_selection()
    {
        await using var controller = new SimulatedMotionController();
        var importer = new ControlledImporter();
        var vm = Create(new JobCoordinator(controller, new PreflightService()), importer);
        var old = vm.ImportCadAsync("old.dxf");
        var first = await importer.WaitFor("old.dxf");
        var latest = vm.ImportCadAsync("latest.dxf");
        var second = await importer.WaitFor("latest.dxf");
        Assert.True(first.Token.IsCancellationRequested);
        second.Result.SetResult(Document("latest.dxf"));
        await latest;
        var message = vm.Message;
        first.Result.SetResult(Document("old.dxf")); // Deliberately ignores cancellation to exercise stale-result guard.
        await old;
        Assert.Equal("latest.dxf", vm.DrawingName);
        Assert.Equal(message, vm.Message);
        Assert.False(vm.IsImporting);
    }

    [Fact]
    public async Task Selecting_builtin_pattern_cancels_pending_import_without_late_override()
    {
        await using var controller = new SimulatedMotionController();
        var importer = new ControlledImporter();
        var vm = Create(new JobCoordinator(controller, new PreflightService()), importer);
        var import = vm.ImportCadAsync("old.dxf");
        var pending = await importer.WaitFor("old.dxf");
        vm.SelectPatternCommand.Execute(vm.Patterns[3]);
        Assert.True(pending.Token.IsCancellationRequested);
        pending.Result.SetResult(Document("old.dxf"));
        await import;
        Assert.Equal("爱心", vm.DrawingName);
        Assert.Equal("内置图案", vm.PatternSource);
        Assert.False(vm.IsImporting);
    }

    [Fact]
    public async Task Import_exception_is_reported_and_does_not_escape_window_event_handler()
    {
        await using var controller = new SimulatedMotionController();
        var importer = new ControlledImporter();
        var vm = Create(new JobCoordinator(controller, new PreflightService()), importer);
        var import = vm.ImportCadAsync("failure.dxf");
        (await importer.WaitFor("failure.dxf")).Result.SetException(new InvalidOperationException("解析器失败"));
        await import;
        Assert.Contains("解析器失败", vm.Message);
        Assert.False(vm.IsImporting);
        Assert.False(vm.CanStart);
    }

    private static MainWindowViewModel Create(JobCoordinator coordinator, IArtworkImporter importer) =>
        new(coordinator, importer, kinematics: new DemoKinematicsModel(SoftLimits.Default)) { OperatorConfirmed = true };
    private static ArtworkDocument Document(string name) => new(name, [[new(new(0), new(0)), new(new(1), new(1))]], []);

    private sealed record Request(CancellationToken Token, TaskCompletionSource<ArtworkDocument> Result);
    private sealed class ControlledImporter : IArtworkImporter
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<Request>> _requests = new();
        private TaskCompletionSource<Request> Slot(string path) => _requests.GetOrAdd(path,
            _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        public Task<Request> WaitFor(string path) => Slot(path).Task.WaitAsync(TimeSpan.FromSeconds(5));
        public Task<ArtworkDocument> ImportAsync(string path, CancellationToken cancellationToken, ImportOptions? options = null)
        {
            var result = new TaskCompletionSource<ArtworkDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            Slot(path).SetResult(new(cancellationToken, result));
            return result.Task;
        }
    }
}
