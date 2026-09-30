using LaserDrawing.Import;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;
using LaserDrawing.App;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;
using LaserDrawing.Persistence;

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
                    // 每条轮廓一个 Figure：多轮廓图案（如 16 条 CAD 折线的 Logo）不能在缩略图里被连成一条。
                    var figures = ((PathGeometry)thumbnail.Data).Figures.ToArray();
                    Assert.Equal(pattern.Contours.Count, figures.Length);
                    for (var index = 0; index < figures.Length; index++)
                    {
                        var segment = Assert.IsType<PolyLineSegment>(Assert.Single(figures[index].Segments));
                        Assert.Equal(pattern.Contours[index].Count - 1, segment.Points.Count);
                    }
                }

                foreach (var pattern in vm.Operator.Patterns)
                {
                    vm.Operator.SelectPatternCommand.Execute(pattern);
                    root.UpdateLayout();
                    Assert.Equal(pattern.Name, vm.Operator.DrawingName);
                    Assert.Equal(pattern.Points.Count, vm.Operator.PreviewPoints.Count);
                    Assert.Same(vm.Operator.PreviewGeometry, preview.Data);
                    var figures = ((PathGeometry)preview.Data).Figures.ToArray();
                    Assert.Equal(pattern.Contours.Count, figures.Length);
                    for (var index = 0; index < figures.Length; index++)
                    {
                        var segment = Assert.IsType<PolyLineSegment>(Assert.Single(figures[index].Segments));
                        Assert.Equal(pattern.Contours[index].Count - 1, segment.Points.Count);
                    }
                }

                var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    vm.Operator.SelectPatternCommand.Execute(vm.Operator.Patterns.Single(pattern => pattern.Id == "snowflake"));
                    root.UpdateLayout();
                    Directory.CreateDirectory(directory);
                    var bitmap = new RenderTargetBitmap(1440, 920, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, "内置图案-雪花.png"));
                    encoder.Save(stream);
                }

                vm.Operator.SelectPatternSourceCommand.Execute("自定义图案");
                root.UpdateLayout();
                var builtinList = Descendants(root).OfType<ScrollViewer>()
                    .Single(scroll => BindingOperations.GetBindingExpression(scroll, UIElement.VisibilityProperty)
                        ?.ParentBinding.Path?.Path == "Operator.IsBuiltInPatternSource");
                Assert.Equal(Visibility.Collapsed, builtinList.Visibility);
                Assert.Equal(Visibility.Visible, Descendants(root).OfType<Button>()
                    .Single(button => button.Content?.ToString() == "导入 CAD 文件（DXF/DWG）").Visibility);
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
    public async Task Import_problems_cannot_push_the_pattern_library_actions_out_of_the_panel()
    {
        // A real drawing reports dozens of skipped entities (dimensions, text, solids). The report has to stay
        // visible, but it must not consume the panel that the save action and the saved list live in.
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        var libraryPath = Path.Combine(Path.GetTempPath(), $"custom-patterns-{Guid.NewGuid():N}.json");
        var entities = new System.Text.StringBuilder("0\nLINE\n10\n0\n20\n0\n11\n50\n21\n50\n");
        for (var index = 0; index < 40; index++) entities.Append("0\nDIMENSION\n10\n0\n20\n0\n");
        await File.WriteAllTextAsync(path, $"0\nSECTION\n2\nENTITIES\n{entities}0\nENDSEC\n0\nEOF\n");
        // Seed the library too: the save action shares the panel with the saved list, so the layout has
        // to hold with the import report and saved cards present at the same time.
        File.WriteAllText(libraryPath, JsonSerializer.Serialize(new CustomPatternLibrary(CustomPatternLibrary.CurrentSchemaVersion,
        [
            new SavedPattern("saved-1", "cat.dxf", "LINE", [new SavedContour([0, 0, 50, 25])], [], 0.05, 10_000, DateTimeOffset.UtcNow)
        ])));

        try
        {
            var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var controller = new SimulatedMotionController();
                try
                {
                    // A running WPF UI thread has this installed, so the import's continuation returns here rather
                    // than to the pool; the view model's preview geometry is a Freezable owned by this thread.
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    var coordinator = new JobCoordinator(controller, new PreflightService());
                    var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                        new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                        customPatternStore: new CustomPatternStore(libraryPath, new FileTextStore()));
                    Assert.Single(vm.Operator.CustomPatterns);
                    vm.Operator.SelectPatternSourceCommand.Execute("自定义图案");
                    CompleteImport(vm.Operator, path);
                    Assert.Equal(40, vm.Operator.ImportIssues.Count);

                    foreach (var (width, height) in new[] { (1440, 920), (1160, 720) })
                    {
                        var window = new MainWindow(vm);
                        var root = (FrameworkElement)window.Content;
                        root.Measure(new Size(width, height));
                        root.Arrange(new Rect(0, 0, width, height));
                        root.UpdateLayout();
                        var save = Descendants(root).OfType<Button>()
                            .Single(button => button.Content?.ToString() == "保存到图案库");
                        var bounds = save.TransformToAncestor(root).TransformBounds(new Rect(save.RenderSize));
                        Assert.True(bounds.Height > 0, $"保存到图案库 被压成了 {bounds.Height:F0} 高（{width}x{height}）");
                        Assert.True(bounds.Top >= -1 && bounds.Bottom <= height + 1,
                            $"保存到图案库 应在 {width}x{height} 首屏内，实际 {bounds.Top:F0}–{bounds.Bottom:F0}");
                        var panel = Descendants(root).OfType<Border>()
                            .Single(border => BindingOperations.GetBindingExpression(border, UIElement.VisibilityProperty)
                                ?.ParentBinding.Path?.Path == "Operator.IsCustomPatternSource");
                        // The panel has to keep real height in the row it shares with the import report; if that row
                        // is squeezed to nothing, everything below the save action becomes unreachable.
                        var panelScroll = Assert.Single(Descendants(panel).OfType<ScrollViewer>());
                        var scrollBounds = panelScroll.TransformToAncestor(root).TransformBounds(new Rect(panelScroll.RenderSize));
                        Assert.True(scrollBounds.Height > 0 && scrollBounds.Bottom <= height + 1,
                            $"自定义图案面板应在 {width}x{height} 首屏内且高度为正，实际 {scrollBounds.Top:F0}–{scrollBounds.Bottom:F0}");
                        // Content below the fold is fine as long as it can be scrolled to.
                        var saved = Descendants(root).OfType<Button>()
                            .Single(button => button.Content?.ToString() == "删除所选图案");
                        var savedBounds = saved.TransformToAncestor(root).TransformBounds(new Rect(saved.RenderSize));
                        Assert.True(savedBounds.Bottom <= height + 1 || panelScroll.ScrollableHeight > 0,
                            $"已保存图案应可见或在面板内可滚动到达（{width}x{height}），实际 {savedBounds.Top:F0}–{savedBounds.Bottom:F0}，可滚动 {panelScroll.ScrollableHeight:F0}");

                        var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                        if (!string.IsNullOrWhiteSpace(directory))
                        {
                            Directory.CreateDirectory(directory);
                            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                            var background = new DrawingVisual();
                            using (var drawing = background.RenderOpen())
                                drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                            bitmap.Render(background);
                            bitmap.Render(root);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var stream = File.Create(Path.Combine(directory, $"导入问题-保存入口-{width}x{height}.png"));
                            encoder.Save(stream);
                        }
                        window.Close();
                    }
                    result.SetResult();
                }
                catch (Exception error) { result.SetException(error); }
                finally
                {
                    controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            File.Delete(path);
            File.Delete(libraryPath);
        }
    }

    /// <summary>Pumps this STA thread's dispatcher until the asynchronous import finishes.</summary>
    private static void CompleteImport(OperatorViewModel operatorViewModel, string path)
    {
        var import = operatorViewModel.ImportCadAsync(path);
        while (!import.IsCompleted)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        import.GetAwaiter().GetResult();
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

                // X 往返输入已移至设备工程师页“工艺配方”页签：先按操作员完成首次布局，再切角色并选中
                // 该页签，让工程师页内容真正进入视觉树；操作员页折叠后其视觉树仍然保留。
                vm.CurrentRole = "设备工程师";
                vm.Engineer.EngineerTab = "工艺配方";
                root.Measure(new Size(1440, 920));
                root.Arrange(new Rect(0, 0, 1440, 920));
                root.UpdateLayout();

                var expectedInputs = new Dictionary<string, (string Name, string BindingPath)>
                {
                    ["PaperDistanceInput"] = ("纸面距离", "Operator.PaperDistance"),
                    ["PaperWidthInput"] = ("W（宽度）", "Operator.Width"),
                    ["PaperHeightInput"] = ("H（高度）", "Operator.Height"),
                    ["PaperCenterXInput"] = ("Xc（中心 X）", "Operator.CenterX"),
                    ["XRecipMinInput"] = ("X 最小位置", "Operator.XMinPosition"),
                    ["XRecipMaxInput"] = ("X 最大位置", "Operator.XMaxPosition"),
                    ["XRecipRoundTripsInput"] = ("手动往返次数", "Operator.XRoundTrips"),
                    ["XRecipTargetPeriodInput"] = ("自动往返目标周期", "Operator.XRoundTripTargetPeriod"),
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
                // 往返开关是复选框：绑定与名称同样受自动化约束，且位于 Xc 与范围输入之间。
                var toggle = Descendants(root).OfType<CheckBox>().Single(box =>
                    AutomationProperties.GetAutomationId(box) == "XReciprocationToggle");
                Assert.Equal("绘图时 X 往返", AutomationProperties.GetName(toggle));
                var toggleBinding = BindingOperations.GetBindingExpression(toggle, CheckBox.IsCheckedProperty);
                Assert.NotNull(toggleBinding);
                // 复选框绑定的是「生效值」：固定 X 图案（内置 Logo）会把它压成关闭，但操作员保存的偏好不被改写。
                Assert.Equal("Operator.IsXReciprocationEffective", toggleBinding.ParentBinding.Path?.Path);

                // 次数模式选择器：自动/手动两项，绑定模式索引；手动次数仅在手动模式可编辑。
                var modeSelector = Descendants(root).OfType<ComboBox>().Single(box =>
                    AutomationProperties.GetAutomationId(box) == "XRecipCountModeSelector");
                Assert.Equal("往返次数", AutomationProperties.GetName(modeSelector));
                Assert.Equal(["自动", "手动"], modeSelector.Items.OfType<ComboBoxItem>().Select(item => item.Content).ToArray());
                var modeBinding = BindingOperations.GetBindingExpression(modeSelector, ComboBox.SelectedIndexProperty);
                Assert.NotNull(modeBinding);
                Assert.Equal("Operator.XRoundTripModeIndex", modeBinding.ParentBinding.Path?.Path);
                var modeSelectorIsEnabled = BindingOperations.GetBinding(modeSelector, UIElement.IsEnabledProperty);
                Assert.NotNull(modeSelectorIsEnabled);
                Assert.Equal("Operator.IsXReciprocationInputEnabled", modeSelectorIsEnabled.Path?.Path);
                var roundTripsInput = paperInputs.Single(input => input.Id == "XRecipRoundTripsInput");
                var roundTripsIsEnabled = BindingOperations.GetBinding(roundTripsInput.Input, UIElement.IsEnabledProperty);
                Assert.NotNull(roundTripsIsEnabled);
                Assert.Equal("Operator.IsXRoundTripsInputEnabled", roundTripsIsEnabled.Path?.Path);
                // 目标周期仅在自动模式下可编辑；数值随操作员设置持久化。
                var periodInput = paperInputs.Single(input => input.Id == "XRecipTargetPeriodInput");
                var periodIsEnabled = BindingOperations.GetBinding(periodInput.Input, UIElement.IsEnabledProperty);
                Assert.NotNull(periodIsEnabled);
                Assert.Equal("Operator.IsXRoundTripTargetPeriodInputEnabled", periodIsEnabled.Path?.Path);


                // 界面顺序：操作员页 Xc 之后是往返开关；X 范围、次数模式选择器与手动次数输入
                // 位于设备工程师页（树中更靠后），但相对顺序保持：范围 → 次数模式 → 手动次数。
                var tree = Descendants(root).ToArray();
                var toggleTreeIndex = Array.IndexOf(tree, toggle);
                var minXTreeIndex = Array.IndexOf(tree,
                    tree.OfType<TextBox>().First(input => AutomationProperties.GetAutomationId(input) == "XRecipMinInput"));
                var centerTreeIndex = Array.IndexOf(tree,
                    tree.OfType<TextBox>().First(input => AutomationProperties.GetAutomationId(input) == "PaperCenterXInput"));
                Assert.True(centerTreeIndex < toggleTreeIndex && toggleTreeIndex < minXTreeIndex,
                    "往返开关必须位于 Xc 之后、X 范围输入之前");
                var modeSelectorTreeIndex = Array.IndexOf(tree, modeSelector);
                var roundTripsTreeIndex = Array.IndexOf(tree, roundTripsInput.Input);
                var maxXTreeIndex = Array.IndexOf(tree,
                    tree.OfType<TextBox>().First(input => AutomationProperties.GetAutomationId(input) == "XRecipMaxInput"));
                Assert.True(maxXTreeIndex < modeSelectorTreeIndex && modeSelectorTreeIndex < roundTripsTreeIndex,
                    "次数模式选择器必须位于 X 范围与手动次数输入之间");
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
    public async Task Offline_roles_render_and_keep_the_footer_action_bar_on_the_operator_page(string role, int width, int height)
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
                // 页脚是演示操作员的批量运行与手动动作操作区（软件停止按钮已从页脚移除，批量停止/暂停承担运行停止）。
                // 它只在操作员页显示：工程/维护页整行高度为 0，页高整块还给各自的工作区。
                var footer = Named(root, "FooterActionBar");
                Assert.Equal(role == "演示操作员", IsShown(footer));
                var footerStart = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "开始批量演示");
                var footerStop = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "停止批量演示");
                Assert.Equal(role == "演示操作员", IsShown(footerStop));
                // 「工程设置」入口已撤下：进入工程页只用角色栏的「设备工程师」按钮。
                Assert.DoesNotContain(Descendants(root).OfType<Button>(), button => button.Content?.ToString() == "工程设置");
                Assert.False(vm.Operator.CanStart);
                Assert.Same(Brushes.SlateGray, vm.Operator.ConnectionBrush);
                Assert.Same(vm.Operator.StartBatchCommand, footerStart.Command);
                Assert.DoesNotContain(Descendants(root).OfType<Button>(), button => button.Content?.ToString() == "软件停止（非急停）");
                foreach (var caption in new[] { "到待机位置", "到打包位置", "打开激光", "关闭激光" })
                {
                    var manual = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == caption);
                    Assert.Equal(Visibility.Visible, manual.Visibility);
                    Assert.Equal(role == "演示操作员", IsShown(manual));
                }
                if (role == "演示操作员")
                {
                    // 操作员页上页脚常驻可见且不越界。
                    var footerBounds = footer.TransformToAncestor(root).TransformBounds(new Rect(footer.RenderSize));
                    Assert.True(footerBounds.Width > 0 && footerBounds.Height > 0);
                    Assert.True(footerBounds.Left >= 0 && footerBounds.Top >= 0 && footerBounds.Right <= width && footerBounds.Bottom <= height,
                        $"Footer action bar is clipped: {footerBounds} in {width}x{height}");
                    // The preview caption and the duration share one line since the single-job controls moved
                    // under the preview; that line must still clear the footer action bar.
                    var duration = Descendants(root).OfType<TextBlock>().Single(text => text.Text.Contains("理论绘制时长"));
                    var durationBounds = duration.TransformToAncestor(root).TransformBounds(new Rect(duration.RenderSize));
                    Assert.True(durationBounds.Bottom < footerBounds.Top && durationBounds.Left >= 0 && durationBounds.Right <= width,
                        "The duration must remain visible above the footer action bar.");
                }
                else
                {
                    // 工程/维护页上页脚行高度为 0：不留空条，工作区拿到全部剩余页高。
                    Assert.Equal(0d, FooterRowHeight(root), 1);
                }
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
                    Assert.All(Descendants(root).OfType<Button>().Where(button => button.Content?.ToString() == "刷新"),
                        button => Assert.Same(vm.Operator.RefreshCommand, button.Command));

                    // Offline role navigation stays available so an engineer can repair a bad controller IP.
                    var engineer = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "设备工程师");
                    Assert.True(engineer.IsEnabled);
                    Assert.Contains("设备未连接也可进入", ToolTipService.GetToolTip(engineer)?.ToString());

                    // An empty playlist cannot start, and a disabled primary button must not look clickable.
                    var batchStart = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "开始批量演示");
                    Assert.False(batchStart.IsEnabled);
                    Assert.Equal((Color)ColorConverter.ConvertFromString("#A9B4C2")!, ((SolidColorBrush)batchStart.Background).Color);

                    // 设备状态带并入页头：控制器型号与“当前身份”不再占位，状态压成一行，页高还给三栏。
                    // 只检查当前可见的操作员页：未显示的角色页仍在可视树里。
                    var texts = Descendants(root).OfType<TextBlock>().Where(IsShown).Select(text => text.Text).ToArray();
                    Assert.DoesNotContain(texts, text => text.StartsWith("●"));            // 原状态带六格的「●  控制器」等标签
                    Assert.DoesNotContain(texts, text => text.Contains("当前身份"));
                    Assert.Equal(1, texts.Count(text => text.Contains("作业状态")));
                    Assert.Contains(texts, text => text.StartsWith("未连接真实设备，状态未知"));   // 离线时的精简状态行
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

    [Fact]
    public async Task Saved_custom_patterns_render_as_selectable_cards_in_the_custom_source()
    {
        var libraryPath = Path.Combine(Path.GetTempPath(), $"custom-patterns-{Guid.NewGuid():N}.json");
        const string dxf = "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n";
        try
        {
            // Seed the library so the view model loads it during construction; no cross-thread awaits needed.
            File.WriteAllText(libraryPath, JsonSerializer.Serialize(new CustomPatternLibrary(CustomPatternLibrary.CurrentSchemaVersion,
            [
                new SavedPattern("saved-1", "cat.dxf", dxf, [new SavedContour([0, 0, 50, 25])], [], 0.05, 10_000, DateTimeOffset.UtcNow)
            ])));

            var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    var controller = new SimulatedMotionController();
                    var coordinator = new JobCoordinator(controller, new PreflightService());
                    var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                        new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                        customPatternStore: new CustomPatternStore(libraryPath, new FileTextStore()));
                    var card = Assert.Single(vm.Operator.CustomPatterns);
                    vm.Operator.SelectPatternSourceCommand.Execute("自定义图案");
                    vm.Operator.SelectCustomPatternCommand.Execute(card);

                    var window = new MainWindow(vm);
                    var root = (FrameworkElement)window.Content;
                    root.Measure(new Size(1440, 920));
                    root.Arrange(new Rect(0, 0, 1440, 920));
                    root.UpdateLayout();

                    var thumbnail = Assert.Single(Descendants(root).OfType<System.Windows.Shapes.Path>(),
                        path => BindingOperations.GetBindingExpression(path, System.Windows.Shapes.Path.DataProperty)
                            ?.ParentBinding.Path?.Path == "PreviewGeometry");
                    var rendered = Assert.IsType<SavedPatternCard>(thumbnail.DataContext);
                    Assert.Equal("cat.dxf", rendered.Name);
                    Assert.Same(rendered.PreviewGeometry, thumbnail.Data);

                    // Selecting the saved card drives the shared preview exactly like a built-in pattern.
                    var preview = Descendants(root).OfType<System.Windows.Shapes.Path>()
                        .Single(path => BindingOperations.GetBindingExpression(path, System.Windows.Shapes.Path.DataProperty)
                            ?.ParentBinding.Path?.Path == "Operator.PreviewGeometry");
                    Assert.Same(vm.Operator.PreviewGeometry, preview.Data);
                    Assert.Equal("cat.dxf", vm.Operator.DrawingName);

                    Assert.True(Descendants(root).OfType<Button>()
                        .Single(button => button.Content?.ToString() == "删除所选图案").IsEnabled);
                    // 库图案不自动显示“无需重复保存”：保存按钮保持可按，按下保存才出现提示。
                    Assert.True(Descendants(root).OfType<Button>()
                        .Single(button => button.Content?.ToString() == "保存到图案库").IsEnabled);

                    var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        Directory.CreateDirectory(directory);
                        foreach (var (width, height) in new[] { (1440, 920), (1160, 720) })
                        {
                            root.Measure(new Size(width, height));
                            root.Arrange(new Rect(0, 0, width, height));
                            root.UpdateLayout();
                            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(root);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var stream = File.Create(Path.Combine(directory, $"操作员-自定义图案库-{width}x{height}.png"));
                            encoder.Save(stream);
                        }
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
        finally { if (File.Exists(libraryPath)) File.Delete(libraryPath); }
    }

    [Fact]
    public async Task Batch_playlist_renders_as_a_full_width_banner_above_the_columns()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new BatchPlaylist(BatchPlaylist.CurrentSchemaVersion, Loop: true, DwellSeconds: 7,
                [new("内置图案", "star"), new("内置图案", "snowflake")])));

            var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    var controller = new SimulatedMotionController();
                    var coordinator = new JobCoordinator(controller, new PreflightService());
                    var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                        new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                        batchPlaylistStore: new BatchPlaylistStore(path, new FileTextStore()));
                    Assert.Equal(2, vm.Operator.BatchPlaylistCards.Count);

                    var window = new MainWindow(vm);
                    var root = (FrameworkElement)window.Content;
                    var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");

                    foreach (var (width, height) in new[] { (1440, 920), (1160, 720) })
                    {
                        root.Measure(new Size(width, height));
                        root.Arrange(new Rect(0, 0, width, height));
                        root.UpdateLayout();

                        var slots = Descendants(root).OfType<System.Windows.Shapes.Path>()
                            .Where(item => BindingOperations.GetBindingExpression(item, System.Windows.Shapes.Path.DataProperty)
                                ?.ParentBinding.Path?.Path == "PreviewGeometry")
                            .ToArray();
                        Assert.Equal(vm.Operator.BatchPlaylistCards.Count, slots.Length);
                        foreach (var slot in slots) Assert.IsType<BatchPlaylistCard>(slot.DataContext);

                        var buttons = Descendants(root).OfType<Button>().Select(button => button.Content?.ToString()).ToArray();
                        foreach (var caption in new[] { "加入当前图形", "删除所选", "上移", "下移", "清空" })
                            Assert.Contains(caption, buttons);

                        var loop = Descendants(root).OfType<CheckBox>().Single(box => box.Content?.ToString() == "循环演示");
                        Assert.True(loop.IsChecked);

                        // The playlist is a full-width banner in the strip the three-step indicator used to occupy.
                        Assert.DoesNotContain(Descendants(root).OfType<TextBlock>(), text => text.Text == "选择图案");
                        Assert.DoesNotContain(Descendants(root).OfType<Expander>(),
                            expander => expander.Header?.ToString() == "批量演示 · 播放清单");

                        var batch = Named(root, "BatchDemoPanel");
                        var single = Named(root, "SingleDemoPanel");
                        var preview = Named(root, "PreviewSurface");
                        var batchAt = batch.TranslatePoint(new Point(0, 0), root);
                        var singleAt = single.TranslatePoint(new Point(0, 0), root);
                        var previewAt = preview.TranslatePoint(new Point(0, 0), root);
                        Assert.True(batchAt.Y + batch.ActualHeight <= previewAt.Y + 1, $"批量横幅应在三栏之上（{width}x{height}）");
                        Assert.True(batch.ActualWidth >= width - 80, $"批量横幅应横跨整页，实际 {batch.ActualWidth:F0}（{width}x{height}）");
                        Assert.True(batch.ActualHeight <= 150, $"批量横幅应保持单行高度，实际 {batch.ActualHeight:F0}（{width}x{height}）");

                        // The run actions moved to the fixed footer action bar (batch start/stop plus the four
                        // manual buttons): the batch precheck runs inside 开始批量演示, so the standalone
                        // 批量预检 button is gone. Manual buttons stay visible while no batch is running.
                        foreach (var caption in new[] { "开始批量演示", "停止批量演示", "到待机位置", "到打包位置", "打开激光", "关闭激光" })
                        {
                            var action = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == caption);
                            var actionAt = action.TranslatePoint(new Point(0, 0), root);
                            Assert.True(actionAt.Y >= batchAt.Y + batch.ActualHeight - 1, $"{caption} 应在横幅之下（{width}x{height}）");
                            Assert.True(action.ActualHeight >= 36, $"{caption} 应保持可点高度，实际 {action.ActualHeight:F0}（{width}x{height}）");
                            Assert.True(actionAt.Y + action.ActualHeight <= height, $"{caption} 应在页脚内（{width}x{height}）");
                        }
                        // 预检已并入演示按钮：清单非空即可点击（点击后先自动批量预检），独立预检按钮不复存在。
                        Assert.DoesNotContain(Descendants(root).OfType<Button>(), button => button.Content?.ToString() == "批量预检");
                        var batchStart = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "开始批量演示");
                        Assert.True(batchStart.IsEnabled);
                        Assert.False(Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "停止批量演示").IsEnabled);

                        // The single-job controls fold away: collapsed by default so the preview keeps its height.
                        Assert.True(singleAt.Y >= previewAt.Y + preview.ActualHeight - 1, $"单张图演示区应在预览下方（{width}x{height}）");
                        // 220px is the floor at the 1160x720 minimum viewport with the single-job controls folded.
                        Assert.True(preview.ActualHeight >= 220, $"预览画布在中栏应保留可读高度，实际 {preview.ActualHeight:F0}（{width}x{height}）");
                        var singleExpander = Assert.IsType<Expander>(single);
                        Assert.False(singleExpander.IsExpanded);
                        singleExpander.IsExpanded = true;
                        root.UpdateLayout();
                        foreach (var caption in new[] { "开始本次演示", "停止演示" })
                        {
                            var folded = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == caption);
                            Assert.True(folded.ActualHeight <= 34, $"{caption} 应缩小，实际 {folded.ActualHeight:F0}（{width}x{height}）");
                        }
                        // 停止演示接管原“暂停当前作业”：绑到停止命令，且空闲时禁用并说明原因。
                        var stopDemo = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "停止演示");
                        Assert.Same(vm.Operator.StopCommand, stopDemo.Command);
                        Assert.False(stopDemo.IsEnabled, "空闲时“停止演示”应禁用");
                        Assert.Equal("当前没有正在执行的演示。", stopDemo.ToolTip?.ToString());
                        singleExpander.IsExpanded = false;
                        root.UpdateLayout();

                        if (!string.IsNullOrWhiteSpace(directory))
                        {
                            Directory.CreateDirectory(directory);
                            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(root);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using var stream = File.Create(Path.Combine(directory, $"操作员-批量演示-{width}x{height}.png"));
                            encoder.Save(stream);
                        }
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
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Selected_cards_and_the_active_pattern_source_are_visually_marked()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)));
                vm.Operator.AddCurrentArtworkToBatchCommand.Execute(null);

                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1440, 920));
                root.Arrange(new Rect(0, 0, 1440, 920));
                root.UpdateLayout();

                var selectedTint = (Color)ColorConverter.ConvertFromString("#EAF3FF")!;
                static bool IsMarked(Button button) =>
                    ((SolidColorBrush)button.Background).Color == (Color)ColorConverter.ConvertFromString("#EAF3FF")!;

                // 内置图案：只有选中的那张带选中色，切一张后标记跟着走。
                var patternCards = Descendants(root).OfType<Button>().Where(button => button.DataContext is PatternCard).ToArray();
                Assert.Equal(vm.Operator.Patterns.Count, patternCards.Length);
                Assert.Single(patternCards, IsMarked);
                Assert.True(IsMarked(patternCards.Single(button => ReferenceEquals(button.DataContext, vm.Operator.SelectedPattern))));
                Assert.Equal(vm.Operator.Patterns[0].Name, ((PatternCard)patternCards.Single(IsMarked).DataContext).Name);

                // 播放清单：选中的槽位带选中色，其余不带。
                var slotCards = Descendants(root).OfType<Button>().Where(button => button.DataContext is BatchPlaylistCard).ToArray();
                Assert.Single(slotCards, IsMarked);
                Assert.Same(vm.Operator.SelectedBatchItem, slotCards.Single(IsMarked).DataContext);

                // 图案来源开关：当前来源带选中色。
                var builtIn = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "内置图案");
                var custom = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "自定义图案");
                Assert.True(IsMarked(builtIn));
                Assert.False(IsMarked(custom));

                vm.Operator.SelectPatternCommand.Execute(vm.Operator.Patterns[3]);
                vm.Operator.SelectBatchItemCommand.Execute(vm.Operator.BatchPlaylistCards[0]);
                root.UpdateLayout();

                var movedCards = Descendants(root).OfType<Button>().Where(button => button.DataContext is PatternCard).ToArray();
                Assert.Single(movedCards, IsMarked);
                Assert.Equal(vm.Operator.Patterns[3].Name, ((PatternCard)movedCards.Single(IsMarked).DataContext).Name);
                Assert.True(IsMarked(slotCards.Single(button => ReferenceEquals(button.DataContext, vm.Operator.SelectedBatchItem))));
                Assert.Equal(selectedTint, ((SolidColorBrush)builtIn.Background).Color);

                var directory = Environment.GetEnvironmentVariable("LASER_DRAWING_UI_QA_DIR");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                    var bitmap = new RenderTargetBitmap(1440, 920, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(directory, "操作员-选中态-1440x920.png"));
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

    /// <summary>
    /// 页头版本号跟着 Directory.Build.props 的 &lt;Version&gt; 走：程序集版本、界面标签与悬停提示三者一致，
    /// 发布脚本读的是同一处，现场报障时报出的号能直接对上发布包。
    /// </summary>
    [Fact]
    public async Task Header_shows_the_product_version_from_the_assembly()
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

                var label = (TextBlock)Named(root, "ApplicationVersionLabel");
                Assert.Equal($"v{vm.ApplicationVersion}", label.Text);
                var assembly = typeof(MainWindowViewModel).Assembly.GetName().Version!;
                Assert.Equal($"{assembly.Major}.{assembly.Minor}.{assembly.Build}", vm.ApplicationVersion);
                Assert.StartsWith(vm.ApplicationVersion, vm.ApplicationVersionDetail);
                // 完整版本信息挂在版本号的底座上：鼠标落在整个标签上都能看到提交号。
                Assert.Equal(vm.ApplicationVersionDetail, ((Border)VisualTreeHelper.GetParent(label)).ToolTip);
                // 页头对三种角色都可见：版本号不是某个角色页的专属信息。
                foreach (var role in new[] { "演示操作员", "设备工程师", "维护管理员" })
                {
                    vm.CurrentRole = role;
                    root.UpdateLayout();
                    Assert.True(IsShown(label), $"version label hidden on {role}");
                }

                window.Close();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static FrameworkElement Named(DependencyObject root, string automationId) =>
        Descendants(root).OfType<FrameworkElement>().Single(element => AutomationProperties.GetAutomationId(element) == automationId);

    /// <summary>页脚行（主网格第三行）的实际高度：只在演示操作员页大于 0，其它角色页为 0。</summary>
    private static double FooterRowHeight(DependencyObject root) =>
        ((Grid)VisualTreeHelper.GetParent(Named(root, "FooterActionBar"))).RowDefinitions[2].ActualHeight;

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    [Theory]
    [InlineData(1440, 920)]
    [InlineData(1160, 720)]
    public async Task Engineer_workspace_opens_on_the_controller_connection_page(int width, int height)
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
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();

                // 打开工程页的落点是第一个页签「控制器连接」（此前是「轴状态」）。
                Assert.Equal("控制器连接", vm.Engineer.EngineerTab);
                var selected = Descendants(root).OfType<TabItem>().Single(item => item.IsSelected);
                Assert.Equal("控制器连接", selected.Header?.ToString());
                Assert.Contains(Descendants(root).OfType<TextBlock>(), text => text.Text == "控制器连接地址");
                Assert.DoesNotContain(Descendants(root).OfType<TextBlock>(), text => text.Text == "真实控制器快照");
                // 工程页上没有页脚操作区，页高整块还给工作区。
                Assert.False(IsShown(Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "开始批量演示")));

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
    [InlineData("控制器连接", "控制器连接地址", 1440, 920)]
    [InlineData("控制器连接", "控制器连接地址", 1160, 720)]
    [InlineData("轴状态", "真实控制器快照", 1440, 920)]
    [InlineData("轴状态", "真实控制器快照", 1160, 720)]
    [InlineData("轴参数", "只读轴参数", 1440, 920)]
    [InlineData("轴参数", "只读轴参数", 1160, 720)]
    [InlineData("轴参数", "轴动态参数（驱动速度 / 加速度）", 1440, 920)]
    [InlineData("轴参数", "轴动态参数（驱动速度 / 加速度）", 1160, 720)]
    [InlineData("伺服回零", "伺服本身回零", 1440, 920)]
    [InlineData("伺服回零", "伺服本身回零", 1160, 720)]
    [InlineData("手动动作", "按住式点动与定位", 1440, 920)]
    [InlineData("手动动作", "按住式点动与定位", 1160, 720)]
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
                // 页签顺序与视图模型一一对应：界面加页签而列表不跟着改，就会出现「打开的不是第一页」这类偏差。
                Assert.Equal(vm.Engineer.EngineerTabs.ToArray(),
                    Descendants(root).OfType<TabItem>().Select(item => item.Header?.ToString() ?? "").ToArray());
                if (tabName == "工艺配方")
                {
                    var toggle = Descendants(root).OfType<CheckBox>().Single(box =>
                        AutomationProperties.GetAutomationId(box) == "DrawingSpeedPriorityToggle");
                    Assert.True(toggle.IsEnabled);
                    // 内置配方随现场勾选状态：X 往返自动调整关闭、超限处局部降速开启；改勾选立刻作用到规划输入。
                    Assert.False(toggle.IsChecked);
                    toggle.IsChecked = true;
                    Assert.True(vm.Operator.PrioritizeDrawingSpeed);
                    toggle.IsChecked = false;
                    Assert.False(vm.Operator.PrioritizeDrawingSpeed);
                    var localSlowdown = Descendants(root).OfType<CheckBox>().Single(box =>
                        AutomationProperties.GetAutomationId(box) == "LocalDynamicSlowdownToggle");
                    Assert.True(localSlowdown.IsEnabled);
                    Assert.True(localSlowdown.IsChecked);
                    localSlowdown.IsChecked = false;
                    Assert.False(vm.Operator.LocalDynamicSlowdown);
                    Assert.False(vm.Operator.PrioritizeDrawingSpeed);
                    // 两项互相独立：开一项不影响另一项。
                    toggle.IsChecked = true;
                    Assert.True(vm.Operator.PrioritizeDrawingSpeed);
                    Assert.False(vm.Operator.LocalDynamicSlowdown);
                    localSlowdown.IsChecked = true;
                    Assert.True(vm.Operator.LocalDynamicSlowdown);
                    Assert.True(vm.Operator.PrioritizeDrawingSpeed);
                    // 回到随包状态，避免影响后续断言与截图。
                    toggle.IsChecked = false;
                    Assert.False(vm.Operator.PrioritizeDrawingSpeed);
                    Assert.True(vm.Operator.LocalDynamicSlowdown);
                    var corner = Descendants(root).OfType<CheckBox>().Single(box => AutomationProperties.GetAutomationId(box) == "CornerFidelityToggle");
                    Assert.True(corner.IsEnabled);
                    Assert.True(corner.IsChecked);
                    Assert.True(vm.Operator.CurrentRecipe.PreserveCorners);
                    corner.IsChecked = false;
                    Assert.False(vm.Operator.CurrentRecipe.PreserveCorners);
                    corner.IsChecked = true;
                    Assert.True(vm.Operator.CurrentRecipe.PreserveCorners);
                    // 尖角保真的最小直线长度就在开关下方，按名称可寻址且与操作员 VM 双向绑定（随包 0，不设下限）。
                    var minLineLength = Descendants(root).OfType<TextBox>().Single(box =>
                        AutomationProperties.GetName(box) == "配方尖角保真最小直线长度");
                    Assert.Equal("0.00", vm.Operator.CornerFidelityMinLineLength);
                    Assert.Equal(vm.Operator.CornerFidelityMinLineLength, minLineLength.Text);
                    minLineLength.Text = "3.50";
                    Assert.Equal(3.5, vm.Operator.CurrentRecipe.CornerFidelityMinLineLengthMm);
                    var curveAcceleration = Descendants(root).OfType<TextBox>().Single(box =>
                        AutomationProperties.GetName(box) == "配方曲线向心加速度");
                    Assert.Equal(vm.Operator.CurveCentripetalAcceleration, curveAcceleration.Text);
                    // 画曲线速度与空走速度输入框按名称可寻址，且与操作员 VM 双向绑定。
                    var curveSpeed = Descendants(root).OfType<TextBox>().Single(box =>
                        AutomationProperties.GetName(box) == "配方画曲线速度");
                    Assert.Equal(vm.Operator.CurveSpeed, curveSpeed.Text);
                    curveSpeed.Text = "44.00";
                    Assert.Equal(44, vm.Operator.CurrentRecipe.CurveSpeedMmPerSecond);
                    var rapidSpeed = Descendants(root).OfType<TextBox>().Single(box =>
                        AutomationProperties.GetName(box) == "配方空走速度");
                    Assert.Equal(vm.Operator.RapidSpeed, rapidSpeed.Text);
                    rapidSpeed.Text = "260.00";
                    Assert.Equal(260, vm.Operator.CurrentRecipe.RapidSpeedMmPerSecond);
                    var standbySpeed = Descendants(root).OfType<TextBox>().Single(box =>
                        AutomationProperties.GetName(box) == "配方待机动作速度");
                    Assert.Equal(vm.Operator.StandbySpeed, standbySpeed.Text);
                    standbySpeed.Text = "150.00";
                    Assert.Equal(150, vm.Operator.CurrentRecipe.StandbySpeedMmPerSecond);
                }
                if (tabName == "伺服回零")
                {
                    var homeButtons = Descendants(root).OfType<Button>()
                        .Where(button => button.Content?.ToString() is "X 轴回零" or "A 轴回零" or "B 轴回零")
                        .ToArray();
                    Assert.Equal(3, homeButtons.Length);
                    Assert.All(homeButtons, button => Assert.Equal(ClickMode.Press, button.ClickMode));
                }
                Assert.DoesNotContain(Descendants(root).OfType<TextBlock>(), text => text.Text == "受控调试");
                // 页脚只在演示操作员页出现：工程页上整条操作区（批量开始/停止与四个手动按钮）都不可见，
                // 但按钮本身仍在可视树里，命令绑定照旧。软件停止按钮已从页脚移除。
                var manualLaserButtons = Descendants(root).OfType<Button>()
                    .Where(button => button.Content?.ToString() is "打开激光" or "关闭激光")
                    .ToArray();
                Assert.Equal(tabName == "激光控制" ? 4 : 2, manualLaserButtons.Length);
                Assert.DoesNotContain(Descendants(root).OfType<Button>(), button => button.Content?.ToString() == "软件停止（非急停）");
                var footerBatchStart = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "开始批量演示");
                var footerBatchStop = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "停止批量演示");
                Assert.Same(vm.Operator.StartBatchCommand, footerBatchStart.Command);
                Assert.Same(vm.Operator.StopBatchCommand, footerBatchStop.Command);
                foreach (var footerButton in new[] { footerBatchStart, footerBatchStop })
                {
                    Assert.False(IsShown(footerButton), $"工程页不应显示页脚操作区：{footerButton.Content}");
                }
                Assert.False(IsShown(Named(root, "FooterActionBar")));
                Assert.Equal(0d, FooterRowHeight(root), 1);
                // 工程页上的手动激光入口只有「激光控制」页自带的那一对，页脚那对随页脚隐藏。
                var footerPanel = Named(root, "FooterActionBar");
                foreach (var laserButton in manualLaserButtons)
                    Assert.Equal(tabName == "激光控制" && !IsDescendantOf(laserButton, footerPanel), IsShown(laserButton));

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

    [Fact]
    public async Task Manual_motion_page_renders_hold_buttons_targets_and_travel_limits()
    {
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                const int width = 1440;
                const int height = 920;
                var controller = new SimulatedMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                coordinator.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };
                vm.Engineer.EngineerTab = "手动动作";
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();

                var tab = Descendants(root).OfType<TabItem>().Single(item => item.IsSelected && item.Header?.ToString() == "手动动作");
                Assert.Equal("手动动作", tab.Header);

                // The selected tab's content is hosted by the TabControl, not inside the TabItem, so scope the
                // search to the engineer workspace (other pages are collapsed or not realized).
                var workspace = Descendants(root).OfType<EngineerWorkspace>().Single();
                var buttons = Descendants(workspace).OfType<Button>().ToArray();
                var holdButtons = buttons
                    .Where(button => button.Content?.ToString() is "JOG+" or "JOG−" or "按住定位")
                    .ToArray();

                Assert.Equal(6, holdButtons.Count(button => button.Content?.ToString() is "JOG+" or "JOG−"));
                Assert.Equal(3, holdButtons.Count(button => button.Content?.ToString() == "按住定位"));
                Assert.Equal(3, buttons.Count(button => button.Content?.ToString() == "停止"));

                // 手动动作页另有“打包位置”区（同样的 UniformGrid 结构与输入框），轴控件以 AutomationId
                // 圈定范围，预算/定位输入的断言都只覆盖三轴按住控件。
                var axisControls = Named(workspace, "AxisHoldControls");
                var axisControlsBottom = axisControls.TransformToAncestor(workspace)
                    .TransformBounds(new Rect(axisControls.RenderSize)).Bottom;

                // Each axis carries its travel budget and its positioning target; both are two-decimal inputs.
                var inputs = Descendants(axisControls).OfType<TextBox>().ToArray();
                Assert.Equal(6, inputs.Length);
                Assert.All(inputs, input => Assert.Equal(2, DecimalField.GetDecimals(input)));

                // The budget input sits above the JOG buttons, and the coordinate plus homing light are on the page.
                var xColumn = holdButtons.Where(button => HoldAction.GetParameter(button).StartsWith('X')).First();
                var xBudget = inputs.OrderBy(input => input.TransformToAncestor(workspace).Transform(new Point()).Y).First();
                var xBudgetBottom = xBudget.TransformToAncestor(workspace).TransformBounds(new Rect(xBudget.RenderSize)).Bottom;
                var jogTop = xColumn.TransformToAncestor(workspace).TransformBounds(new Rect(xColumn.RenderSize)).Top;
                Assert.True(xBudgetBottom <= jogTop, $"budget input must sit above the jog buttons ({xBudgetBottom} > {jogTop})");
                Assert.Equal(3, Descendants(workspace).OfType<System.Windows.Shapes.Ellipse>().Count());
                Assert.Contains(Descendants(workspace).OfType<TextBlock>(), block => block.Text is "未回零" or "已回零");

                // Every hold button is a press-and-hold control, not a click command.
                Assert.All(holdButtons, button =>
                {
                    Assert.NotNull(HoldAction.GetBeginCommand(button));
                    Assert.NotNull(HoldAction.GetEndCommand(button));
                    Assert.False(string.IsNullOrWhiteSpace(HoldAction.GetParameter(button)));
                });
                Assert.Equal(["X-", "X+", "A-", "A+", "B-", "B+"], holdButtons
                    .Where(button => button.Content?.ToString() is "JOG+" or "JOG−")
                    .Select(HoldAction.GetParameter));

                // The simulated controller reports every axis homed and both inputs have usable defaults, so the
                // positioning buttons are ready to press (the disabled case is covered by the view-model tests).
                var positioning = holdButtons.Where(button => button.Content?.ToString() == "按住定位").ToArray();
                Assert.All(positioning, button => Assert.True(button.IsEnabled));
                Assert.All(positioning, button => Assert.True(string.IsNullOrEmpty(button.ToolTip?.ToString())));

                // The travel budget is on the page, so the operator sees the limit the press will honour.
                Assert.Contains(Descendants(workspace).OfType<TextBlock>(), text => text.Text.Contains("点动最大步进"));

                // 点动方向设置不再显示在页面上：勾选项、保存按钮与说明文字已撤下，
                // 映射仍由 machine.json 配置并照常作用于按住点动。
                Assert.DoesNotContain(Descendants(workspace).OfType<CheckBox>(),
                    box => (box.Content?.ToString() ?? "").EndsWith("JOG+ 取反"));
                Assert.DoesNotContain(buttons, button => button.Content?.ToString() == "保存点动方向");
                Assert.DoesNotContain(Descendants(workspace).OfType<TextBlock>(), text => text.Text.Contains("点动方向（JOG+）"));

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
    public async Task Hold_button_still_starts_a_press_after_its_page_is_unloaded_and_loaded_again()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var begins = 0;
                var ends = 0;
                var button = new Button();
                HoldAction.SetParameter(button, "X+");
                HoldAction.SetBeginCommand(button, new RelayCommand(_ => begins++));
                HoldAction.SetEndCommand(button, new RelayCommand(_ => ends++));

                void Press() => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                    Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                void Release() => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                    Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });

                Press();
                Release();
                Assert.Equal(1, begins);
                Assert.Equal(1, ends);

                Press();
                button.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.Equal(2, begins);
                Assert.Equal(2, ends);
                button.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Press();
                Release();

                Assert.Equal(3, begins);
                Assert.Equal(3, ends);
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(1440, 920)]
    [InlineData(1160, 720)]
    public async Task A_press_reports_its_status_below_the_axis_controls_instead_of_pushing_them_down(int width, int height)
    {
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                var controller = new FlakyMotionController();
                var coordinator = new JobCoordinator(controller, new PreflightService());
                coordinator.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                // A machine.json is what enables the direction editing and its save, so the render shows the state
                // the operator will actually meet rather than the disabled state of a configuration-less run.
                var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(new ZMotionOptions
                {
                    ControllerIp = "192.168.0.9",
                    Engineering = new EngineeringConfiguration
                    {
                        X = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 100, StopMode = 2, MaxDistance = 1 } },
                        A = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 20, StopMode = 2, MaxDistance = 1 } },
                        B = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 20, StopMode = 2, MaxDistance = 1 } }
                    }
                }));
                var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                    new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                    machineConfigurationPath: "machine.json", textFileStore: store,
                    machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
                vm.Engineer.EngineerTab = "手动动作";
                var window = new MainWindow(vm);
                var root = (FrameworkElement)window.Content;
                void Layout()
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                }

                Layout();
                var workspace = Descendants(root).OfType<EngineerWorkspace>().Single();
                var xJog = Descendants(workspace).OfType<Button>().Single(button => HoldAction.GetParameter(button) == "X+");
                // 手动动作页另有“打包位置”UniformGrid，轴控件以 AutomationId 圈定。
                var axisControls = Named(workspace, "AxisHoldControls");
                var beforeY = xJog.TransformToAncestor(workspace).Transform(new Point()).Y;
                var axisControlsBottom = axisControls.TransformToAncestor(workspace).TransformBounds(new Rect(axisControls.RenderSize)).Bottom;

                // 点动方向映射不再显示在页面上：直接修改配置草稿并保存，持久化结果与按住点动
                // 实际执行的方向仍然一致（X 轴草稿即 Axes[0]，与原页面勾选项绑定一致）。
                Assert.False(vm.ConfigurationEditor.Draft.Axes[0].JogDirectionInverted);
                vm.ConfigurationEditor.Draft.Axes[0].JogDirectionInverted = true;
                ((AsyncCommand)vm.ConfigurationEditor.SaveJogDirectionsCommand).ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.Contains("X 轴 取反（坐标减小）", vm.Engineer.JogDirectionText);
                Assert.True(ZMotionOptions.Parse(store.Contents).Engineering!.X!.Jog!.InvertDirection);

                // The press is the state that used to add a line above the axes and shift the JOG buttons down.
                vm.Engineer.PressHoldMotionAsync("X+").GetAwaiter().GetResult();
                coordinator.RefreshAsync(CancellationToken.None).GetAwaiter().GetResult();
                vm.Engineer.Refresh();
                Layout();

                Assert.True(vm.Engineer.IsHoldMotionActive);
                // The press followed the mapping the page reports: JOG+ on an inverted axis travels towards smaller
                // coordinates, and the recorded instruction is bounded by the same step as before.
                Assert.Equal([(EngineeringAxis.X, -20d)], controller.Jogs);
                var afterY = xJog.TransformToAncestor(workspace).Transform(new Point()).Y;
                Assert.Equal(beforeY, afterY, 1);

                // The travel report is on the page — and below the axis controls it must not disturb.
                var status = Descendants(workspace).OfType<TextBlock>().First(block => block.Text.Contains("已移动"));
                Assert.Contains("已移动", vm.Engineer.HoldMotionText);
                var statusTop = status.TransformToAncestor(workspace).Transform(new Point()).Y;
                Assert.True(statusTop >= axisControlsBottom,
                    $"the press status must sit below the axis controls ({statusTop} < {axisControlsBottom})");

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
                    using var stream = File.Create(Path.Combine(directory, $"设备工程师-手动动作-按住中-{width}x{height}.png"));
                    encoder.Save(stream);
                }

                window.Close();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>True when the element and every ancestor are visible; the window is never shown in these tests.</summary>
    private static bool IsShown(DependencyObject element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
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
