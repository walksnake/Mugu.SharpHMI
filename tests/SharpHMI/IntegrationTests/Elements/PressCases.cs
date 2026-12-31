using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Mugu.SharpHMI.Wpf;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>在真实控件上用可控时钟核验按压边界和单向高亮。</summary>
internal static class PressCases
{
    /// <summary>不依赖系统调度即可推进到毫秒边界。</summary>
    private sealed class Clock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => 1000;
        /// <summary>由用例推进逻辑时钟。</summary>
        public override long GetTimestamp() => Now;
    }

    /// <summary>独立统计每次触发及所携参数。</summary>
    private sealed class Command(Action<object?> action) : ICommand
    {
        /// <summary>此夹具不模拟外部权限。</summary>
        public bool CanExecute(object? parameter) => true;
        /// <summary>委托负责核对参数和调用次数。</summary>
        public void Execute(object? parameter) => action(parameter);
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }

    /// <summary>两种按钮共用同一个延时状态机。</summary>
    [Case]
    private static void Press_ThresholdAndCancel_ReleasesOnce()
    {
        foreach (var b in new Button[] { new Button(), new SelectableButton() })
        {
            var clock = new Clock();
            int starts = 0, stops = 0;
            b.CommandParameter = "A";
            Press.SetDelay(b, 3000);
            Press.SetCommand(b, new Command(p => { Check(Equals(p, "A")); starts++; }));
            Press.SetReleaseCommand(b, new Command(_ => stops++));
            var hold = new PressSession(Mount(b), clock);
            hold.Begin(1);
            Check(Press.GetHolding(b));
            clock.Now = 2999;
            hold.Tick();
            hold.End();
            Check(starts == 0 && stops == 0 && !Press.GetHolding(b));
            hold.Begin(1);
            hold.Begin(2);
            clock.Now += 3000;
            hold.Tick();
            clock.Now++;
            hold.Tick();
            b.IsEnabled = false;
            hold.End();
            Check(starts == 1 && stops == 1);
        }
    }

    /// <summary>零延时按下立即触发，失去页面后必须只释放一次。</summary>
    [Case]
    private static void Press_ZeroDelayAndUnload_PairsExactlyOnce()
    {
        var b = Mount(new Button());
        int started = 0, released = 0;
        Press.SetCommand(b, new Command(_ => started++));
        Press.SetReleaseCommand(b, new Command(_ => released++));
        var state = new PressSession(b);
        state.Begin(Key.Space);
        state.Begin(Key.Enter);
        Check(started == 1 && released == 0);
        Host.Content = null;
        Flush();
        state.End();
        Check(started == 1 && released == 1 && !Press.GetHolding(b));
    }

    /// <summary>即使请求成功也等待反馈，合法值零不能充当空值。</summary>
    [Case]
    private static void GroupButton_ModeChange_WaitsForFeedback()
    {
        var a = new SelectableButton { Text = "点动", TintIcon = true };
        var b = new SelectableButton { Text = "连续", Orientation = Orientation.Vertical };
        GroupButton.SetValue(a, 0);
        GroupButton.SetValue(b, 1);
        int requests = 0;
        var group = Mount(new GroupButton { Command = new Command(_ => requests++), Children = { a, b } });
        Check(a.Template != null && !a.Selected && !b.Selected);
        Check(((FrameworkElement)a.Template!.FindName("Tint", a)).Visibility == Visibility.Visible);
        group.SelectedValue = 0;
        Check(a.Selected && !b.Selected);
        a.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requests == 1 && a.Selected);
        group.AllowReselect = true;
        a.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requests == 2 && a.Selected);
        group.IsPending = true;
        a.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requests == 2);
        group.IsPending = false;
        group.SelectedValue = 1;
        Check(b.Selected && !a.Selected);
        b.Visibility = Visibility.Hidden;
        Check(!b.Selected);
    }

    /// <summary>坏质量灯必须有非颜色提示。</summary>
    [Case]
    private static void StatusIndicator_MissingSample_ShowsQuestion()
    {
        var lamp = Mount(new StatusIndicator());
        var mark = (Viewbox)lamp.Template.FindName("Unknown", lamp);
        Check(mark.IsVisible);
        lamp.State = false;
        Check(!mark.IsVisible);
        lamp.State = true;
        Check(!mark.IsVisible);
        lamp.State = null;
        Check(mark.IsVisible);
    }
}
