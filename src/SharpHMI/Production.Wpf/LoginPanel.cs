using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>在原主导航下校验身份。保留触屏数字区，并支持本机账户的非数字口令。</summary>
public sealed class LoginPanel : UserControl
{
    private readonly TextBox _name = new() { Text = "admin", Width = 350, Height = 50 };
    private readonly PasswordBox _password = new() { Width = 350, Height = 50, FontSize = 42, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { Foreground = Brushes.Firebrick, FontSize = 21, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ProductionSession _session;
    public event Action? SignedIn;
    public bool FollowLanguage { get; set; }
    private readonly Label _title = new() { FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Label _account = new() { Width = 100, Margin = new(10, 0, 0, 0) };
    private readonly Button _submit = new() { Width = 100, Height = 50, Margin = new(10, 0, 0, 0) };

    /// <summary>声明式页面默认使用宿主唯一生产会话。</summary>
    public LoginPanel() : this(ProductionResources.Current.Session) { }

    /// <summary>登录和首次建户共用页内入口，退出页面即销毁口令。</summary>
    public LoginPanel(ProductionSession session)
    {
        _session = session;
        Mugu.SharpHMI.Wpf.Keyboard.SetLayout(_name, KeyboardLayout.Text);
        _submit.Click += (_, _) => Login();
        Loaded += (_, _) =>
        {
            if (FollowLanguage) HmiResources.Current.LanguageChanged += Translate;
            Translate();
        };
        _password.KeyUp += (_, e) => { if (e.Key == Key.Enter) Login(); };
        Unloaded += (_, _) =>
        {
            if (FollowLanguage) HmiResources.Current.LanguageChanged -= Translate;
            _password.Clear();
        };
        var form = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 60, 0, 0) };
        form.Children.Add(_title);
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 10),
            Children = { _name, _account } });
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _password, _submit } });
        form.Children.Add(Keys());
        form.Children.Add(_error);
        Content = form;
    }

    /// <summary>切换语言不重建账号与密码框。</summary>
    private void Translate()
    {
        bool create = _session.NeedsAdministrator;
        bool english = FollowLanguage && HmiResources.Current.English;
        _account.Content = english ? "Account" : "账户";
        _title.Content = english ? (create ? "Create local administrator" : "Enter account and password")
            : (create ? "创建本机管理员账户" : "请输入账户和密码");
        _submit.Content = english ? (create ? "Create" : "Sign in") : (create ? "创建" : "登录");
    }

    /// <summary>沿用旧机四行三列键位，Del 清空全部密码。</summary>
    private FrameworkElement Keys()
    {
        var keys = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Width = 200, Height = 250, Margin = new(0, 10, 0, 0) };
        foreach (var key in "1 2 3 4 5 6 7 8 9 . 0 Del".Split(' '))
        {
            var button = new Button { Content = key, Height = 50, Width = 50, FontSize = 21 };
            button.Click += (_, _) => _password.Password = key == "Del" ? "" : _password.Password + key;
            keys.Children.Add(button);
        }
        return keys;
    }

    /// <summary>系统权限由会话实际身份决定，错误留在本页且不记录凭据。</summary>
    private void Login()
    {
        try
        {
            var name = _name.Text.Trim();
            if (_session.NeedsAdministrator) _session.InitializeAdministrator(name, _password.Password);
            if (_session.Login(name, _password.Password)) SignedIn?.Invoke();
            else _error.Text = "账户名或密码不正确。";
        }
        catch (Exception ex) { _error.Text = ex.Message; }
        finally { _password.Clear(); }
    }
}
