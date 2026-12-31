using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Mugu.SharpHMI.Wpf;

/// <summary>非阻塞提示不获取焦点，重复消息重新计时，避免遮挡键盘。</summary>
public sealed class OperatorNotice : ContentControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>提示层不拦截底层按钮的释放事件。</summary>
    public OperatorNotice()
    {
        Focusable = false;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        _timer.Tick += (_, _) => Hide();
        Unloaded += (_, _) => Hide();
    }

    /// <summary>放在原位键盘的另一侧。</summary>
    public void Show(string text)
    {
        _timer.Stop();
        Content = text;
        VerticalAlignment = InlineNumberPad.Find(this)?.IsVisible == true ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Visibility = Visibility.Visible;
        _timer.Start();
    }

    /// <summary>切换输入时立即收起旧提示。</summary>
    public void Hide()
    {
        _timer.Stop();
        Visibility = Visibility.Collapsed;
    }
}
