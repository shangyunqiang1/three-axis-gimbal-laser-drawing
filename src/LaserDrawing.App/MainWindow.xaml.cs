using System.Windows;
using Microsoft.Win32;

namespace LaserDrawing.App;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PasswordRequired += RequestRolePassword;
        viewModel.PasswordChangeRequired += RequestPasswordChange;
    }

    private void RequestRolePassword(string role)
    {
        if (DataContext is not MainWindowViewModel viewModel) return;
        RolePasswordDialog.RequestLogin(this, role, password => viewModel.CompleteRoleLogin(role, password));
    }

    private void RequestPasswordChange(string role)
    {
        if (DataContext is not MainWindowViewModel viewModel) return;
        RolePasswordDialog.RequestNewPassword(
            this,
            role,
            viewModel.CurrentRole,
            (currentPassword, newPassword) => viewModel.CompletePasswordChange(role, currentPassword, newPassword));
    }

    private async void ImportCad_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 CAD 图案",
            Filter = "CAD 图纸 (*.dxf;*.dwg)|*.dxf;*.dwg|ASCII DXF 图纸 (*.dxf)|*.dxf|DWG 图纸 (*.dwg)|*.dwg|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true && DataContext is MainWindowViewModel viewModel)
            await viewModel.Operator.ImportCadAsync(dialog.FileName);
    }
}
