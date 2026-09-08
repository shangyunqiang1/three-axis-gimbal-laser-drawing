using System.Windows;
using Microsoft.Win32;

namespace LaserDrawing.App;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private async void ImportCad_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 CAD 图案",
            Filter = "ASCII DXF 图纸 (*.dxf)|*.dxf|DWG 图纸（需要适配器） (*.dwg)|*.dwg|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true && DataContext is MainWindowViewModel viewModel)
            await viewModel.Operator.ImportCadAsync(dialog.FileName);
    }
}
