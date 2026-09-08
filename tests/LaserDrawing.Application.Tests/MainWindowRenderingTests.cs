using LaserDrawing.Import;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LaserDrawing.App;
using LaserDrawing.Device.Simulator;

namespace LaserDrawing.Application.Tests;

public sealed class MainWindowRenderingTests
{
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
                    var home = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "X 轴回零");
                    Assert.Same(vm.Engineer.HomeAxisCommand, home.Command);
                    var tab = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "机构标定");
                    Assert.Same(vm.Engineer.SelectEngineerTabCommand, tab.Command);
                }
                else
                {
                    var export = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "导出诊断包");
                    var backup = Descendants(root).OfType<Button>().Single(button => button.Content?.ToString() == "备份运行记录");
                    Assert.Same(vm.Maintenance.ExportDiagnosticsCommand, export.Command);
                    Assert.Same(vm.Maintenance.BackupHistoryCommand, backup.Command);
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
