using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Mugu.SharpHMI.Wpf;

/// <summary>只有显式绑定按住命令时才接管输入，普通按钮继续使用 Click。</summary>
public static class Press
{
    private static readonly DependencyPropertyKey HoldingKey = DependencyProperty.RegisterAttachedReadOnly(
        "Holding", typeof(bool), typeof(Press), new PropertyMetadata(false));
    public static readonly DependencyProperty HoldingProperty = HoldingKey.DependencyProperty;
    /// <summary>按压视觉状态与设备采样独立。</summary>
    public static bool GetHolding(ButtonBase item) => (bool)item.GetValue(HoldingProperty);
    /// <summary>只允许内部输入会话改变按压状态。</summary>
    internal static void SetHolding(ButtonBase item, bool value) => item.SetValue(HoldingKey, value);

    private static readonly DependencyProperty SessionProperty =
        DependencyProperty.RegisterAttached("Session", typeof(PressSession), typeof(Press));

    public static readonly DependencyProperty DelayProperty = DependencyProperty.RegisterAttached(
        "Delay", typeof(int), typeof(Press), new PropertyMetadata(0, Changed), value => (int)value >= 0);
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(Press), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty ReleaseCommandProperty = DependencyProperty.RegisterAttached(
        "ReleaseCommand", typeof(ICommand), typeof(Press), new PropertyMetadata(null, Changed));

    /// <summary>返回触发前必须持续按住的毫秒数。</summary>
    public static int GetDelay(ButtonBase item) => (int)item.GetValue(DelayProperty);
    /// <summary>改变阈值时取消旧计时。</summary>
    public static void SetDelay(ButtonBase item, int value) => item.SetValue(DelayProperty, value);
    /// <summary>没有命令时保留按钮原生行为。</summary>
    public static ICommand? GetCommand(ButtonBase item) => (ICommand?)item.GetValue(CommandProperty);
    /// <summary>显式绑定后才接管输入。</summary>
    public static void SetCommand(ButtonBase item, ICommand? value) => item.SetValue(CommandProperty, value);
    /// <summary>按下时保存配对命令，避免释放到其他目标。</summary>
    public static ICommand? GetReleaseCommand(ButtonBase item) => (ICommand?)item.GetValue(ReleaseCommandProperty);
    /// <summary>仅点动等成对操作需要绑定释放。</summary>
    public static void SetReleaseCommand(ButtonBase item, ICommand? value) => item.SetValue(ReleaseCommandProperty, value);

    /// <summary>替换绑定前按原参数配对释放，避免新命令收到旧按压。</summary>
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not ButtonBase button) throw new ArgumentException("按住行为仅适用于按钮。");
        if (button.GetValue(SessionProperty) is PressSession old) old.End();
        else if (GetCommand(button) != null) button.SetValue(SessionProperty, new PressSession(button));
    }
}
