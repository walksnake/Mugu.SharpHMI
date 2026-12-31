using System.Windows;
using System.Windows.Controls;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>切换身份始终校验密码，只有管理员可以创建、停用和修改账户。</summary>
public sealed class UserPanel : ProductionPanel
{
    private TextBox account = null!;
    private PasswordBox password = null!;
    private TextBox target = null!;
    private PasswordBox newPassword = null!;
    private ComboBox role = null!;
    private CheckBox enabled = null!;
    private DataGrid table = null!;
    private IReadOnlyList<User> users = [];

    /// <summary>账户变化后销毁原始密码输入，受限账户不获取管理员列表。</summary>
    protected override UIElement Build(bool reset)
    {
        table = Table();
        account = new TextBox { Width = 155 };
        password = new PasswordBox { Width = 155 };
        var login = Row(Label(T("账户", "Name")), account, Label(T("密码", "Password")), password,
            AsyncButton(T("登录", "Sign in"), Login, true),
            ActionButton(T("退出登录", "Sign out"), Session.Logout));
        var heading = T("登录与账户维护", "Sign in and manage accounts");
        var current = Session.CurrentUser;
        var summary = Label($"{T("当前身份", "Signed in")}    {current.Name}   ·   {RoleName(current.Role)}", color: Muted);
        if (Session.NeedsAdministrator)
            return Page(heading, table, login, AsyncButton(T("初始化首位管理员", "Create initial administrator"), Initialize));
        if (!Session.IsAdmin) return Page(heading, table, summary, login, Label(T("账户维护仅限管理员。", "Only administrators can edit users.")));
        var management = Editor();
        var result = Page(heading, table, summary, login, management);
        List();
        table.SelectionChanged += (_, _) => Pick();
        return result;
    }

    /// <summary>输入区域与登录表单分离，角色变动必须明确按保存。</summary>
    private UIElement Editor()
    {
        target = new TextBox { Width = 130 };
        newPassword = new PasswordBox { Width = 130 };
        role = new ComboBox { Width = 145, ItemsSource = Enum.GetValues<Role>().Select(RoleName).ToArray(), SelectedIndex = 0 };
        enabled = new CheckBox { Content = T("启用", "Enabled"), IsChecked = true,
            Padding = new Thickness(6, 8, 10, 8), VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        return Row(Label(T("用户名", "User")), target, Label(T("新密码", "New PIN")), newPassword, role, enabled,
            ActionButton(T("新建", "New"), Clear), AsyncButton(T("保存账户", "Save"), Save, true));
    }

    /// <summary>身份来源可由宿主替换，耗时的凭据校验不阻塞触摸线程。</summary>
    private async Task Login()
    {
        var name = account.Text;
        var secret = password.Password;
        password.Clear();
        var session = Session;
        bool success = await Task.Run(() => session.Login(name, secret));
        Inform(success ? T("登录成功", "Signed in") : T("登录失败，请检查账户与密码。", "Sign-in failed."), !success);
    }

    /// <summary>仅新建的本地库显示此入口，不在配置文件内存放初始密码。</summary>
    private async Task Initialize()
    {
        var session = Session;
        var name = account.Text;
        var secret = password.Password;
        password.Clear();
        await Task.Run(() =>
        {
            session.InitializeAdministrator(name, secret);
            session.Login(name, secret);
        });
    }

    /// <summary>保存时校验角色和停用策略，不将密码保留在视图中。</summary>
    private async Task Save()
    {
        var user = new User(target.Text, (Role)role.SelectedIndex, enabled.IsChecked == true);
        var secret = newPassword.Password;
        newPassword.Clear();
        var session = Session;
        await Task.Run(() => session.SaveUser(user, secret));
        List();
        Inform(T("账户设置已保存。", "Account saved."));
    }

    /// <summary>清空旧行，准备创建新账户。</summary>
    private void Clear()
    {
        table.SelectedIndex = -1;
        target.Clear();
        newPassword.Clear();
        enabled.IsChecked = true;
        role.SelectedIndex = 0;
    }

    /// <summary>选择账户仅复制公开字段，原密码永不回显。</summary>
    private void Pick()
    {
        if (table.SelectedIndex < 0) return;
        var user = users[table.SelectedIndex];
        target.Text = user.Name;
        role.SelectedIndex = (int)user.Role;
        enabled.IsChecked = user.Enabled;
        newPassword.Clear();
    }

    /// <summary>展示管理员可用的角色和当前启用状态。</summary>
    private void List()
    {
        users = Session.ListUsers();
        Rows(table, T("账户|角色|状态", "Account|Role|Status"),
            users.Select(x => new[] { x.Name, RoleName(x.Role),
                x.Enabled ? T("启用", "Enabled") : T("停用", "Disabled") }));
        Inform(T("修改角色时可留空新密码。新建账户请设置密码。", "Leave the password blank to keep it unchanged."));
    }

    /// <summary>角色标识独立于界面文字。</summary>
    private string RoleName(Role value) => English ? value.ToString() : value switch
    {
        Role.Operator => "操作员", Role.Engineer => "工程师", Role.Administrator => "管理员", _ => "观察员"
    };
}
