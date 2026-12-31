using System.Runtime.InteropServices;
using System.Windows;

namespace Mugu.SharpHMI.Wpf;

/// <summary>仅读取系统输入窗状态，不启动外部程序、不修改系统设置。</summary>
internal sealed class SystemKeyboardProvider : IKeyboardProvider
{
    /// <summary>兼容 Windows 触摸输入面板和系统屏幕键盘。</summary>
    public bool TryShow(FrameworkElement editor) => Visible("IPTip_Main_Window") || Visible("OSKMainClass");

    /// <summary>仅由控件触发的输入查询使用，不做后台轮询。</summary>
    private static bool Visible(string className)
    {
        var window = FindWindow(className, null);
        return window != IntPtr.Zero && IsWindowVisible(window);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
}
