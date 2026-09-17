using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LaserDrawing.App;

/// <summary>Role authentication and password changes with inline validation.</summary>
internal sealed class RolePasswordDialog : Window
{
    private static readonly Brush BrandBrush = new SolidColorBrush(Color.FromRgb(11, 99, 217));
    private static readonly Brush SurfaceBrush = new SolidColorBrush(Color.FromRgb(247, 250, 253));
    private static readonly Brush DialogBorderBrush = new SolidColorBrush(Color.FromRgb(211, 222, 234));
    private static readonly Brush MutedTextBrush = new SolidColorBrush(Color.FromRgb(96, 115, 138));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(184, 48, 48));

    private readonly bool _isPasswordChange;
    private readonly Func<string, string?>? _login;
    private readonly Func<string, string, string?>? _changePassword;
    private readonly PasswordBox _currentPasswordBox = CreatePasswordBox("当前密码");
    private readonly PasswordBox _newPasswordBox = CreatePasswordBox("密码");
    private readonly PasswordBox _confirmationBox = CreatePasswordBox("确认新密码");
    private readonly Border _errorPanel;
    private readonly TextBlock _errorText;

    private RolePasswordDialog(
        string role,
        bool isPasswordChange,
        string? actingRole,
        Func<string, string?>? login,
        Func<string, string, string?>? changePassword)
    {
        _isPasswordChange = isPasswordChange;
        _login = login;
        _changePassword = changePassword;

        Title = isPasswordChange ? $"修改{role}密码" : $"{role} 登录";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MinHeight = isPasswordChange ? 485 : 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = SurfaceBrush;
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var shell = new Border
        {
            Background = Brushes.White,
            BorderBrush = DialogBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(1)
        };
        var layout = new DockPanel();
        shell.Child = layout;

        var header = BuildHeader(role, isPasswordChange, actingRole);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var body = new StackPanel { Margin = new Thickness(30, 25, 30, 26) };
        layout.Children.Add(body);
        if (isPasswordChange)
        {
            body.Children.Add(CreateIntro("更新前需要验证当前登录账户的密码。新密码仅保存在本机的加盐哈希中。"));
            body.Children.Add(CreateLabel($"当前登录账户密码（{actingRole}）"));
            body.Children.Add(_currentPasswordBox);
            body.Children.Add(CreateLabel("新密码", new Thickness(0, 17, 0, 6)));
            body.Children.Add(_newPasswordBox);
            body.Children.Add(CreateLabel("确认新密码", new Thickness(0, 17, 0, 6)));
            body.Children.Add(_confirmationBox);
            body.Children.Add(new TextBlock
            {
                Text = "至少 8 个字符。保存后立即生效，下次登录请使用新密码。",
                Foreground = MutedTextBrush,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            body.Children.Add(CreateIntro("请输入本机账户密码，以进入设备配置、机构标定和维护页面。"));
            body.Children.Add(CreateLabel("登录密码"));
            body.Children.Add(_newPasswordBox);
            body.Children.Add(new TextBlock
            {
                Text = "密码仅用于本机身份验证。连续输入错误时，请重新确认账户和密码。",
                Foreground = MutedTextBrush,
                FontSize = 12,
                Margin = new Thickness(0, 9, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        _errorText = new TextBlock
        {
            Foreground = ErrorBrush,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        _errorPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 245, 245)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(244, 193, 193)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 16, 0, 0),
            Child = _errorText,
            Visibility = Visibility.Collapsed
        };
        body.Children.Add(_errorPanel);

        var buttons = new Grid { Margin = new Thickness(0, 23, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cancel = CreateButton("取消", false);
        cancel.IsCancel = true;
        Grid.SetColumn(cancel, 1);
        buttons.Children.Add(cancel);
        var accept = CreateButton(isPasswordChange ? "保存新密码" : "确认登录", true);
        accept.IsDefault = true;
        accept.Click += (_, _) => Accept();
        Grid.SetColumn(accept, 3);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        Content = shell;
        Loaded += (_, _) => (isPasswordChange ? _currentPasswordBox : _newPasswordBox).Focus();
    }

    public static void RequestLogin(Window owner, string role, Func<string, string?> authenticate)
    {
        var dialog = new RolePasswordDialog(role, false, null, authenticate, null) { Owner = owner };
        dialog.ShowDialog();
    }

    public static void RequestNewPassword(
        Window owner,
        string targetRole,
        string actingRole,
        Func<string, string, string?> changePassword)
    {
        var dialog = new RolePasswordDialog(targetRole, true, actingRole, null, changePassword) { Owner = owner };
        dialog.ShowDialog();
    }

    private static Border BuildHeader(string role, bool isPasswordChange, string? actingRole)
    {
        var header = new Border
        {
            Background = BrandBrush,
            Padding = new Thickness(30, 24, 30, 23),
            CornerRadius = new CornerRadius(6, 6, 0, 0)
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = isPasswordChange ? "账户安全" : "身份验证",
            Foreground = new SolidColorBrush(Color.FromRgb(209, 230, 255)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = isPasswordChange ? $"修改 {role} 密码" : $"登录 {role}",
            Foreground = Brushes.White,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 5, 0, 0)
        });
        panel.Children.Add(new TextBlock
        {
            Text = isPasswordChange
                ? $"当前操作身份：{actingRole}"
                : "三轴云台激光绘图 · 本地账户登录",
            Foreground = new SolidColorBrush(Color.FromRgb(220, 236, 255)),
            FontSize = 12,
            Margin = new Thickness(0, 7, 0, 0)
        });
        header.Child = panel;
        return header;
    }

    private static TextBlock CreateIntro(string text) => new()
    {
        Text = text,
        Foreground = MutedTextBrush,
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 20)
    };

    private static TextBlock CreateLabel(string text, Thickness? margin = null) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromRgb(49, 80, 111)),
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
        Margin = margin ?? new Thickness(0, 0, 0, 6)
    };

    private static PasswordBox CreatePasswordBox(string name)
    {
        var box = new PasswordBox
        {
            Height = 38,
            Padding = new Thickness(11, 7, 11, 7),
            BorderBrush = DialogBorderBrush,
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
            FontSize = 14
        };
        AutomationProperties.SetName(box, name);
        box.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Enter)
            {
                var window = Window.GetWindow(box) as RolePasswordDialog;
                window?.Accept();
                eventArgs.Handled = true;
            }
        };
        return box;
    }

    private static Button CreateButton(string text, bool primary) => new()
    {
        Content = text,
        Height = 38,
        MinWidth = primary ? 116 : 82,
        Padding = new Thickness(14, 0, 14, 0),
        Background = primary ? BrandBrush : Brushes.White,
        Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(49, 80, 111)),
        BorderBrush = primary ? BrandBrush : DialogBorderBrush,
        BorderThickness = new Thickness(1),
        FontWeight = FontWeights.SemiBold,
        Cursor = Cursors.Hand
    };

    private void Accept()
    {
        var error = _isPasswordChange ? ValidateAndChangePassword() : ValidateAndLogin();
        if (error is null)
        {
            DialogResult = true;
            return;
        }

        _errorText.Text = error;
        _errorPanel.Visibility = Visibility.Visible;
    }

    private string? ValidateAndLogin()
    {
        if (string.IsNullOrWhiteSpace(_newPasswordBox.Password)) return "请输入登录密码。";
        return _login is null ? "无法完成登录，请稍后重试。" : _login(_newPasswordBox.Password);
    }

    private string? ValidateAndChangePassword()
    {
        if (string.IsNullOrWhiteSpace(_currentPasswordBox.Password)) return "请输入当前登录账户的密码。";
        if (_newPasswordBox.Password.Length < 8) return "新密码至少需要 8 个字符。";
        if (_newPasswordBox.Password != _confirmationBox.Password) return "两次输入的新密码不一致。";
        return _changePassword is null
            ? "无法保存密码，请稍后重试。"
            : _changePassword(_currentPasswordBox.Password, _newPasswordBox.Password);
    }
}
