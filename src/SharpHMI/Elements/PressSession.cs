using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Mugu.SharpHMI.Wpf;

/// <summary>一次输入最多产生一次触发和一次配对释放，时间按单调时钟计算。</summary>
internal sealed class PressSession
{
    private readonly ButtonBase _button;
    private readonly TimeProvider _clock;
    private readonly DispatcherTimer _timer;
    private object? _source, _parameter;
    private ICommand? _release;
    private Window? _window;
    private long _start;
    private bool _fired;

    /// <summary>事件随按钮存活，窗口订阅只保留在按压期间。</summary>
    internal PressSession(ButtonBase button, TimeProvider? clock = null)
    {
        _button = button;
        _clock = clock ?? TimeProvider.System;
        _timer = new(DispatcherPriority.Input, button.Dispatcher);
        _timer.Tick += (_, _) => Tick();
        button.PreviewMouseLeftButtonDown += MouseDown;
        button.PreviewMouseMove += (_, e) => CheckBounds(Mouse.PrimaryDevice, e.GetPosition(button));
        button.PreviewMouseLeftButtonUp += (_, e) => Finish(Mouse.PrimaryDevice, e);
        button.LostMouseCapture += (_, _) => Finish(Mouse.PrimaryDevice);
        button.MouseLeave += (_, _) => Finish(Mouse.PrimaryDevice);
        button.PreviewTouchDown += TouchDown;
        button.PreviewTouchMove += (_, e) => CheckBounds(e.TouchDevice, e.GetTouchPoint(button).Position);
        button.PreviewTouchUp += (_, e) => Finish(e.TouchDevice, e);
        button.TouchLeave += (_, e) => Finish(e.TouchDevice);
        button.LostTouchCapture += (_, e) => Finish(e.TouchDevice);
        button.PreviewKeyDown += KeyDown;
        button.PreviewKeyUp += (_, e) => Finish(e.Key, e);
        button.LostKeyboardFocus += (_, _) => { if (_source is Key) End(); };
        button.Unloaded += Cancel;
        button.IsEnabledChanged += (_, _) => End();
        button.IsVisibleChanged += (_, _) => End();
    }

    /// <summary>触摸提升的鼠标事件不产生第二次请求。</summary>
    private void MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Press.GetCommand(_button) == null) return;
        e.Handled = true;
        if (_source == null && e.StylusDevice == null && _button.CaptureMouse()) Begin(Mouse.PrimaryDevice);
    }

    /// <summary>首个触点独占本次会话，忽略其他手指。</summary>
    private void TouchDown(object? sender, TouchEventArgs e)
    {
        if (Press.GetCommand(_button) == null) return;
        e.Handled = true;
        if (_source == null && _button.CaptureTouch(e.TouchDevice)) Begin(e.TouchDevice);
    }

    /// <summary>键盘长按产生的重复消息不重置计时。</summary>
    private void KeyDown(object sender, KeyEventArgs e)
    {
        if (Press.GetCommand(_button) == null || e.Key is not (Key.Space or Key.Enter)) return;
        e.Handled = true;
        if (!e.IsRepeat) Begin(e.Key);
    }

    /// <summary>在按下时冻结参数，防止回收行或切页后释放到另一目标。</summary>
    internal void Begin(object source)
    {
        if (_source != null || !_button.IsEnabled || !_button.IsVisible) return;
        _source = source;
        Press.SetHolding(_button, true);
        _start = _clock.GetTimestamp();
        _parameter = _button.CommandParameter;
        _release = Press.GetReleaseCommand(_button);
        _window = Window.GetWindow(_button);
        if (_window != null) _window.Deactivated += Cancel;
        Tick();
    }

    /// <summary>过期回调只能检查当前会话的实际经过时间。</summary>
    internal void Tick()
    {
        _timer.Stop();
        if (_source == null || _fired) return;
        var remaining = TimeSpan.FromMilliseconds(Press.GetDelay(_button)) - _clock.GetElapsedTime(_start);
        if (remaining > TimeSpan.Zero)
        {
            _timer.Interval = remaining;
            _timer.Start();
            return;
        }
        var command = Press.GetCommand(_button);
        if (!_button.IsEnabled || !_button.IsVisible || !Equals(_parameter, _button.CommandParameter) ||
            command?.CanExecute(_parameter) != true) return;
        _fired = true;
        command.Execute(_parameter);
    }

    /// <summary>窗口失活和卸载复用相同的取消路径。</summary>
    private void Cancel(object? sender, EventArgs e) => End();

    /// <summary>捕获期间路由目标仍是原按钮，额外按实际坐标判断是否移出。</summary>
    private void CheckBounds(object source, Point point)
    {
        if (!new Rect(_button.RenderSize).Contains(point)) Finish(source);
    }

    /// <summary>其他触点抬起不能释放仍在按住的命令。</summary>
    private void Finish(object source, RoutedEventArgs? args = null)
    {
        if (!Equals(_source, source)) return;
        if (args != null) args.Handled = true;
        End();
    }

    /// <summary>先清空会话再释放捕获，允许捕获丢失事件同步重入。</summary>
    internal void End()
    {
        if (_source is not { } source) return;
        _timer.Stop();
        if (_window != null) _window.Deactivated -= Cancel;
        var release = _fired ? _release : null;
        var parameter = _parameter;
        _window = null;
        _source = _parameter = _release = null;
        _fired = false;
        Press.SetHolding(_button, false);
        if (source is TouchDevice touch) _button.ReleaseTouchCapture(touch);
        if (source is MouseDevice && _button.IsMouseCaptured) _button.ReleaseMouseCapture();
        if (release?.CanExecute(parameter) == true) release.Execute(parameter);
    }
}
