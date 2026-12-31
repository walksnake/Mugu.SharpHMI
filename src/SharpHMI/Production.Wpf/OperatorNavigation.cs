using System.Windows;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>界面根据当前会话决定登录回跳，写许可仍由生产策略独立复核。</summary>
public static class OperatorNavigation
{
    /// <summary>先认证再创建目标控件，权限不足时返回宿主指定的公共页面。</summary>
    public static FrameworkElement Require(this ProductionResources module, Role minimum,
        Func<FrameworkElement> open, Action retry, Action denied)
    {
        bool Allowed() => module.Session.CurrentUser is { Enabled: true } user && user.Role >= minimum;
        if (Allowed()) return open();
        return module.SignIn(() =>
        {
            if (Allowed()) retry();
            else denied();
        });
    }

    /// <summary>登录成功后回到发起导航的页面。</summary>
    public static LoginPanel SignIn(this ProductionResources module, Action success)
    {
        var login = new LoginPanel(module.Session) { FollowLanguage = true };
        login.SignedIn += success;
        return login;
    }

    /// <summary>列表和弹出层共享当前告警与语言，不创建历史查询。</summary>
    public static AlarmPanel ActivePanel(this ProductionResources module) => new()
    {
        Session = module.Session, ActiveOnly = true, FollowLanguage = true,
        State = module.State, ResolveMessage = module.State.Message
    };

    /// <summary>连接状态与设备类型分开，避免把模拟站标为现场在线。</summary>
    public static string StationStatus(this HmiResources host, string id)
    {
        if (!host.Engine.IsOnline(id)) return host.English ? "Offline" : "离线";
        if (host.Devices.Single(d => d.Id == id).Driver == "Memory") return host.English ? "Simulated" : "模拟";
        return host.English ? "Online" : "在线";
    }
}
