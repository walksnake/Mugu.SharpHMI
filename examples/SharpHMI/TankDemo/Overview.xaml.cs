using System.Windows;
using System.Windows.Controls;

namespace TankDemo;

/// <summary>工艺页面通过 XAML 绑定，模拟器工况由验收宿主切换。</summary>
public partial class Overview : UserControl
{
    /// <summary>不在页面建立设备连接。</summary>
    public Overview() => InitializeComponent();

    /// <summary>改变从站输入，所有后续显示均取自协议通道。</summary>
    private void Scenario(object sender, RoutedEventArgs e)
    {
        var sim = App.Instance.Plant;
        switch (((Button)sender).Tag)
        {
            case "High": sim.SetLevels(72, 1000); break;
            case "Normal": sim.SetLevels(72, 485); break;
            case "Cycle": sim.Cycle = true; break;
            case "Pause": sim.Cycle = false; break;
        }
    }
}
