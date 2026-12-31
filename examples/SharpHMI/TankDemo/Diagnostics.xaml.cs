using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mugu.SharpHMI.Wpf;

namespace TankDemo;

/// <summary>诊断页面不增加 PLC 采集次数，数据来自已有快照。</summary>
public partial class Diagnostics : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, string> _addresses;
    private readonly Simulation _sim = App.Instance.Plant;
    private bool English => HmiResources.Current.Language == "en-US";

    /// <summary>动态生成地址说明，设备点表只定义一次。</summary>
    public Diagnostics()
    {
        InitializeComponent();
        _addresses = HmiResources.Current.Devices.SelectMany(d => d.Tags.Select(t =>
            ($"{d.Id}.{t.Id}", $"{t.Area}  {t.Offset}"))).ToDictionary(x => x.Item1, x => x.Item2);
        _timer.Tick += Refresh;
        Loaded += (_, e) => { Refresh(this, e); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>只刷新变化行，保留用户选择和滚动位置。</summary>
    private void Refresh(object? sender, EventArgs args)
    {
        var names = (English ? "Point,Area / offset,Value,Quality,Time,Epoch" : "点位,数据区 / 偏移,读数,质量,采样时间,代次").Split(',');
        for (var i = 0; i < names.Length; i++) Items.Columns[i].Header = names[i];
        LinkA.Content = Link("A", _sim.A.Online);
        LinkB.Content = Link("B", _sim.B.Online);
        Counts.Text = $"A    RX  {_sim.A.ReadCount}     TX  {_sim.A.WriteCount}        B    RX  {_sim.B.ReadCount}     TX  {_sim.B.WriteCount}";
        var selected = Items.SelectedIndex;
        Items.ItemsSource = HmiResources.Current.Engine.Snapshot.Select(p => new Row(p.Key,
            _addresses.GetValueOrDefault(p.Key, "ƒ"), p.Value.IsGood ? p.Value.Value : "—",
            HmiResources.Current.Engine.RequiresReview(p.Key) ? English ? "Review" : "待核对" : p.Value.IsGood ? "Good" : p.Value.Error,
            p.Value.Time.ToLocalTime().ToString("HH:mm:ss.fff"),
            p.Value.Generation, p.Value.Version)).ToArray();
        Items.SelectedIndex = selected;
    }

    /// <summary>明确提示下一次点击的效果。</summary>
    private string Link(string station, bool online) => station + (online ?
        English ? " · Disconnect" : " · 断开连接" : English ? " · Restore" : " · 恢复连接");

    /// <summary>现场测试只对本机模拟器注入故障。</summary>
    private void ToggleLink(object sender, RoutedEventArgs e)
    {
        var slave = (string)((Button)sender).Tag == "A" ? _sim.A : _sim.B;
        slave.Online = !slave.Online;
        Refresh(sender, e);
    }

    /// <summary>只让下一笔写在执行后丢失响应。</summary>
    private void Lose(object sender, RoutedEventArgs e)
    {
        _sim.B.DropNextWriteResponse = true;
        ((MainWindow)Window.GetWindow(this)).Report(English ? "B will drop one write response" : "B 站将丢弃下一次写应答");
    }

    /// <summary>明确核对所选实时值，不发送任何补写。</summary>
    private void CheckValue(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this);
        if (Items.SelectedItem is not Row row)
        {
            window.Report(English ? "Select a point first" : "请先选中待核对的点位");
            return;
        }
        if (MessageBox.Show($"{row.Key} = {row.Value}", English ? "Confirm current value" : "确认当前值已核对",
            MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        try
        {
            var done = HmiResources.Current.Engine.Reconcile(row.Key, row.Version);
            window.Report(done ? English ? "Checked" : "核对完成" :
                English ? "No matching unresolved request" : "无符合条件的待核对请求");
        }
        catch (Exception error) { window.Report(error.Message); }
    }

    /// <summary>显示版本与操作核对版本一致。</summary>
    private sealed record Row(string Key, string Address, object? Value, string Quality, string Time, long Generation, long Version);
}
