using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mugu.SharpHMI.Wpf;

namespace TankDemo;

/// <summary>按同一记录时间关联历史，缺样断线不插值。</summary>
public partial class Trends : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>后台记录常驻，历史查询只在页面可见时进行。</summary>
    public Trends()
    {
        InitializeComponent();
        _timer.Tick += Refresh;
        Loaded += (_, e) => { Refresh(this, e); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>历史不可用时清除旧图，防止误判为当前数据。</summary>
    private void Refresh(object? sender, EventArgs e)
    {
        var session = App.Instance.Session;
        try
        {
            var a = session.History("PLC_A.Level", 300).ToDictionary(p => p.Time, p => p.Value);
            var b = session.History("Calc.BPercent", 300);
            TimeChart.ItemsSource = b.Select(p => new ChartSample(p.Time.ToUnixTimeMilliseconds(),
                (double)(p.Value ?? 0), p.Value.HasValue)).ToArray();
            XY.ItemsSource = b.Select(p => new ChartSample((double)(a.GetValueOrDefault(p.Time) ?? 0),
                (double)(p.Value ?? 0), p.Value.HasValue && a.GetValueOrDefault(p.Time).HasValue)).ToArray();
            if (b.LastOrDefault() is { Value: decimal y } last && a.GetValueOrDefault(last.Time) is decimal x)
                Pie.ItemsSource = new[] { new PieSlice("A", (double)x), new PieSlice("B", (double)y) };
            else Pie.ItemsSource = null;
        }
        catch (Exception error)
        {
            TimeChart.ItemsSource = XY.ItemsSource = Pie.ItemsSource = null;
            ((MainWindow)Window.GetWindow(this)).Report(error.Message);
        }
    }

    /// <summary>启用模拟变化便于观察曲线。</summary>
    private void Start(object sender, RoutedEventArgs e) => App.Instance.Plant.Cycle = true;
    /// <summary>保持现场样本不变，历史记录继续。</summary>
    private void Hold(object sender, RoutedEventArgs e) => App.Instance.Plant.Cycle = false;
}
