using LaserDrawing.Import;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LaserDrawing.App;
using LaserDrawing.Device.Simulator;

namespace LaserDrawing.Application.Tests;

public sealed class MainWindowRenderingTests
{
    [Fact]
    public async Task Builtin_pattern_preview_tracks_the_selected_pattern_content()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1440, 920));
                root.Arrange(new Rect(0, 0, 1440, 920));
                root.UpdateLayout();
                var preview = Descendants(root).OfType<System.Windows.Shapes.Path>()
                    .Single(path => BindingOperations.GetBindingExpression(path, System.Windows.Shapes.Path.DataProperty)
                        ?.ParentBinding.Path?.Path == "Operator.PreviewGeometry");
                var thumbnails = Descendants(root).OfType<System.Windows.Shapes.Path>()
                    .Where(path => BindingOperations.GetBindingExpression(path, System.Windows.Shapes.Path.DataProperty)
                        ?.ParentBinding.Path?.Path == "ThumbnailGeometry")
                    .ToArray();

                Assert.Equal(vm.Operator.Patterns.Count, thumbnails.Length);
                foreach (var thumbnail in thumbnails)
                {
                    var pattern = Assert.IsType<PatternCard>(thumbnail.DataContext);
                    Assert.Same(pattern.ThumbnailGeometry, thumbnail.Data);
                    var figure = Assert.Single(((PathGeometry)thumbnail.Data).Figures);
                    var segment = Assert.IsType<PolyLineSegment>(Assert.Single(figure.Segments));
                    Assert.Equal(pattern.Points.Count - 1, segment.Points.Count);
                }

                foreach (var pattern in vm.Operator.Patterns)
                {
                    vm.Operator.SelectPatternCommand.Execute(pattern);
                    root.UpdateLayout();
                    Assert.Equal(pattern.Name, vm.Operator.DrawingName);
                    Assert.Equal(pattern.Points.Count, vm.Operator.PreviewPoints.Count);
                    Assert.Same(vm.Operator.PreviewGeometry, preview.Data);
                    var figure = Assert.Single(((PathGeometry)preview.Data).Figures);
                    var segment = Assert.IsType<PolyLineSegment>(Assert.Single(figure.Segments));
                    Assert.Equal(pattern.Points.Count - 1, segment.Points.Count);
                }

                var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    vm.Operator.SelectPatternCommand.Execute(vm.Operator.Patterns.Single(pattern => pattern.Id == "lotus"));
                    root.UpdateLayout();
                    Directory.CreateDirectory(directory);
                    var bitmap = new RenderTargetBitmap(1440, 920, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, "内置图案-莲花.png"));
                    encoder.Save(stream);
                }

                vm.Operator.SelectPatternSourceCommand.Execute("自定义图案");
                root.UpdateLayout();
                var builtinList = Descendants(root).OfType<ScrollViewer>()
                    .Single(scroll => BindingOperations.GetBindingExpression(scroll, UIElement.VisibilityProperty)
                        ?.ParentBinding.Path?.Path == "Operator.IsBuiltInPatternSource");
                Assert.Equal(Visibility.Collapsed, builtinList.Visibility);
                Assert.Equal(Visibility.Visible, Descendants(root).OfType<Button>()
                    .Single(button => button.Content?.ToString() == "导入 CAD 文件（DXF）").Visibility);
                var customGuidance = Descendants(root).OfType<Border>()
                    .Single(border => BindingOperations.GetBindingExpression(border, UIElement.VisibilityProperty)
                        ?.ParentBinding.Path?.Path == "Operator.IsCustomPatternSource");
                Assert.Equal(Visibility.Visible, customGuidance.Visibility);
                Assert.Equal("尚未导入", vm.Operator.DrawingName);

                if (!string.IsNullOrWhiteSpace(directory))
                {
                    root.Measure(new Size(1160, 720));
                    root.Arrange(new Rect(0, 0, 1160, 720));
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(1160, 720, 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (var drawing = background.RenderOpen())
                        drawing.DrawRectangle(window.Background, null, new Rect(0, 0, 1160, 720));
                    bitmap.Render(background);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, "自定义图案-未导入-1160x720.png"));
                    encoder.Save(stream);
                }

                window.Close();
                controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Paper_setup_inputs_expose_unique_automation_metadata_and_keep_bindings()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1440, 920));
                root.Arrange(new Rect(0, 0, 1440, 920));
                root.UpdateLayout();

                var expectedInputs = new Dictionary<string, (string Name, string BindingPath)>
                {
                    ["PaperDistanceInput"] = ("纸面距离", "Operator.PaperDistance"),
                    ["PaperWidthInput"] = ("W（宽度）", "Operator.Width"),
                    ["PaperHeightInput"] = ("H（高度）", "Operator.Height"),
                    ["PaperCenterXInput"] = ("Xc（中心 X）", "Operator.CenterX"),
                    ["PaperVerticalOffsetInput"] = ("ΔZ（上下偏移）", "Operator.VerticalOffset")
                };
                var paperInputs = Descendants(root).OfType<TextBox>()
                    .Select(input => new
                    {
                        Input = input,
                        Id = AutomationProperties.GetAutomationId(input),
                        Name = AutomationProperties.GetName(input)
                    })
                    .Where(input => expectedInputs.ContainsKey(input.Id))
                    .ToArray();

                Assert.Equal(expectedInputs.Count, paperInputs.Length);
                Assert.Equal(paperInputs.Length, paperInputs.Select(input => input.Id).Distinct().Count());
                foreach (var paperInput in paperInputs)
                {
                    var expected = expectedInputs[paperInput.Id];
                    Assert.Equal(expected.Name, paperInput.Name);
                    var binding = BindingOperations.GetBindingExpression(paperInput.Input, TextBox.TextProperty);
                    Assert.NotNull(binding);
                    Assert.Equal(expected.BindingPath, binding.ParentBinding.Path?.Path);
                    Assert.True(binding.Status is not (BindingStatus.PathError or BindingStatus.UpdateSourceError),
                        $"Broken paper setup binding {expected.BindingPath}: {binding.Status}");
                }

                window.Close();
                controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("演示操作员", 1440, 920)]
    [InlineData("演示操作员", 1160, 720)]
    [InlineData("设备工程师", 1160, 720)]
    [InlineData("维护管理员", 1160, 720)]
    public async Task Offline_roles_render_and_keep_software_stop_visible(string role, int width, int height)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = role };
                if (role == "设备工程师") vm.Engineer.EngineerTab = "机构标定";
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
                Assert.Equal(width, root.ActualWidth);
                var stop = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "软件停止（非急停）");
                var bounds = stop.TransformToAncestor(root).TransformBounds(new Rect(stop.RenderSize));
                Assert.True(bounds.Width > 0 && bounds.Height > 0);
                Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= width && bounds.Bottom <= height,
                    $"Software stop is clipped: {bounds} in {width}x{height}");
                Assert.False(vm.Operator.CanStart);
                Assert.Same(Brushes.SlateGray, vm.Operator.ConnectionBrush);
                Assert.Same(vm.Operator.StopCommand, stop.Command);
                foreach (var element in Descendants(root).Prepend(root))
                {
                    var values = element.GetLocalValueEnumerator();
                    while (values.MoveNext())
                    {
                        var binding = BindingOperations.GetBindingExpression(element, values.Current.Property);
                        if (binding is null) continue;
                        Assert.True(binding.Status is not (BindingStatus.PathError or BindingStatus.UpdateSourceError),
                            $"Broken role binding {binding.ParentBinding.Path?.Path} on {element.GetType().Name}: {binding.Status}");
                    }
                }
                if (role == "演示操作员")
                {
                    var duration = Descendants(root).OfType<TextBlock>().Single(text => text.Text.StartsWith("理论绘制时长"));
                    var durationBounds = duration.TransformToAncestor(root).TransformBounds(new Rect(duration.RenderSize));
                    Assert.True(durationBounds.Bottom < bounds.Top && durationBounds.Left >= 0 && durationBounds.Right <= width,
                        "The duration must remain visible above the fixed stop footer.");
                    Assert.All(Descendants(root).OfType<Button>().Where(button => button.Content?.ToString() == "刷新"),
                        button => Assert.Same(vm.Operator.RefreshCommand, button.Command));
                }
                else if (role == "设备工程师")
                {
                    Assert.Contains(Descendants(root).OfType<TextBlock>(), text => text.Text.Contains("基准面回差 δLB"));
                    var tab = Descendants(root).OfType<TabItem>().Single(item => item.Header?.ToString() == "机构标定");
                    Assert.True(tab.IsSelected);
                    Assert.DoesNotContain(Descendants(root).OfType<Button>(), button => button.Content?.ToString() == "X 轴回零");
                }
                else
                {
                    var export = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "导出诊断包");
                    var backup = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "备份运行记录");
                    var backupPanel = Assert.IsType<StackPanel>(backup.Parent);
                    var records = Descendants(root).OfType<ItemsControl>().Single(control =>
                        BindingOperations.GetBinding(control, ItemsControl.ItemsSourceProperty)?.Path?.Path == "Maintenance.RunRecordDisplays");
                    Assert.Same(vm.Maintenance.ExportDiagnosticsCommand, export.Command);
                    Assert.Same(vm.Maintenance.BackupHistoryCommand, backup.Command);
                    Assert.Equal(Visibility.Collapsed, backupPanel.Visibility);
                    Assert.Equal(Visibility.Visible, records.Visibility);

                    vm.Maintenance.SelectAdministratorTabCommand.Execute("配置备份");
                    root.UpdateLayout();
                    Assert.Equal(Visibility.Visible, backupPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, records.Visibility);
                }

                var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                    bitmap.Render(background);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, $"{role}-{width}x{height}.png"));
                    encoder.Save(stream);
                }
                window.Close();
                controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("轴状态", "真实控制器快照", 1440, 920)]
    [InlineData("轴状态", "真实控制器快照", 1160, 720)]
    [InlineData("轴设置", "机器连接与轴映射", 1440, 920)]
    [InlineData("轴设置", "机器连接与轴映射", 1160, 720)]
    [InlineData("伺服回零", "伺服本身回零", 1440, 920)]
    [InlineData("伺服回零", "伺服本身回零", 1160, 720)]
    [InlineData("手动动作", "受控点动", 1440, 920)]
    [InlineData("手动动作", "受控点动", 1160, 720)]
    [InlineData("机构标定", "保存机构标定", 1440, 920)]
    [InlineData("机构标定", "保存机构标定", 1160, 720)]
    [InlineData("工艺配方", "实际参与预检与规划的配方", 1440, 920)]
    [InlineData("工艺配方", "实际参与预检与规划的配方", 1160, 720)]
    [InlineData("激光控制", "手动激光输出", 1440, 920)]
    [InlineData("激光控制", "手动激光输出", 1160, 720)]
    public async Task Engineer_tabs_render_only_the_selected_task(string tabName, string marker, int width, int height)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };
                vm.Engineer.EngineerTab = tabName;
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();

                Assert.Single(Descendants(root).OfType<TabItem>(), item => item.IsSelected && item.Header?.ToString() == tabName);
                Assert.Contains(Descendants(root).OfType<TextBlock>(), text => text.Text == marker);
                Assert.DoesNotContain(Descendants(root).OfType<TextBlock>(), text => text.Text == "受控调试");
                var manualLaserButtons = Descendants(root).OfType<Button>()
                    .Where(button => button.Content?.ToString() is "打开激光" or "关闭激光")
                    .ToArray();
                Assert.Equal(tabName == "激光控制" ? 2 : 0, manualLaserButtons.Length);
                var stop = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "软件停止（非急停）");
                var stopBounds = stop.TransformToAncestor(root).TransformBounds(new Rect(stop.RenderSize));
                Assert.True(stopBounds.Right <= width && stopBounds.Bottom <= height, $"Software stop is clipped: {stopBounds}");

                var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                    bitmap.Render(background);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, $"设备工程师-{tabName}-{width}x{height}.png"));
                    encoder.Save(stream);
                }

                window.Close();
                controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
