using System.Windows;
using System.Windows.Controls;
using Link = Mugu.SharpHMI.Wpf.Declarations.Point;

namespace Mugu.SharpHMI.Wpf;

/// <summary>单目标控件命令不保留页面引用到应用生命周期。</summary>
internal sealed class PointCommands(FrameworkElement view, HmiResources host, string id, Action refresh)
{
    private readonly string _key = Link.GetKey(view);
    private readonly string _kind = Link.GetAction(view);
    private Guid _press;
    internal bool Holding => _press != Guid.Empty;
    internal bool Pending { get; private set; }

    /// <summary>动作发起时重新验证，禁止自动化跳过禁用状态。</summary>
    internal bool Allowed() => !Pending && host.Engine.CanRequest(id);

    /// <summary>模式命令由组独占，其余按钮只走按住链路。</summary>
    internal void Attach()
    {
        if (view is GroupButton group)
        {
            if (group.Command != null || _kind != "Select") throw new InvalidOperationException("按钮组命令冲突");
            group.Command = new UiCommand(Execute, Allowed);
        }
        else if (view is Button button)
        {
            if (button.Command != null || Press.GetCommand(button) != null || Press.GetReleaseCommand(button) != null)
                throw new InvalidOperationException($"按钮命令冲突 {_key}");
            if (_kind == "Jog") Press.SetReleaseCommand(button, new UiCommand(_ => Release()));
            Press.SetCommand(button, new UiCommand(Execute, Allowed));
        }
    }

    /// <summary>卸载时释放旧目标，在途回执仍由引擎接收。</summary>
    internal void Detach()
    {
        Release();
        if (view is GroupButton group) group.Command = null;
        if (view is not Button button) return;
        Press.SetCommand(button, null);
        Press.SetReleaseCommand(button, null);
    }

    /// <summary>只有当前按压持有的编号可以结束点动。</summary>
    private void Release()
    {
        if (Holding) host.Jog.End(_key, _press);
    }

    /// <summary>组保持旧反馈，直到独立采集确认新值。</summary>
    private async void Execute(object? parameter)
    {
        if (!view.IsEnabled || !view.IsVisible || !Allowed()) return;
        Pending = true;
        Link.SetIsPending(view, true);
        if (view is GroupButton group) group.IsPending = true;
        try
        {
            var result = _kind == "Jog" ? await Jog() : await Change(parameter);
            if (result != null && result.State != WriteState.Readback) host.Report($"{_key}  {result.Detail}");
        }
        catch (Exception ex) { host.Report($"{_key}  {ex.Message}"); }
        finally
        {
            _press = Guid.Empty;
            Pending = false;
            Link.SetIsPending(view, false);
            if (view is GroupButton done) done.IsPending = false;
            refresh();
        }
    }

    /// <summary>延时由 Press 负责，此处只配对一次按压。</summary>
    private Task<WriteReceipt> Jog()
    {
        if (host.Jog.IsBusy(_key)) throw new InvalidOperationException("目标正在操作");
        _press = Guid.NewGuid();
        return host.Jog.BeginActionAsync(host.Engine, id, _press);
    }

    /// <summary>反转和模式都以实际设备反馈为准。</summary>
    private async Task<WriteReceipt?> Change(object? input)
    {
        object? current = host.Engine.Snapshot[_key].ValidValue;
        if (_kind == "Toggle" && current is bool state) input = !state;
        if (Equals(input, current) || view is GroupButton group && Equals(input, group.SelectedValue)) return null;
        var ticket = host.Engine.Preview(id, input);
        if (!Equals(ticket.Original, current)) throw new InvalidOperationException("反馈变化，请重试");
        return await host.Engine.SubmitAsync(ticket, true);
    }

}
