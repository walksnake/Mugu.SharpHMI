using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;

namespace TankDemo;

/// <summary>显式 --verify 使用独立数据库，对发布后的同一窗口逐页验收。</summary>
public partial class MainWindow
{
    /// <summary>以有限步骤与退出码供定向测试脚本复核。</summary>
    private async void Verify(object sender, RoutedEventArgs e)
    {
        var file = Path.Combine(App.Instance.Folder, "acceptance.json");
        try
        {
            await Until(() => _host.Engine.Snapshot["Calc.Delta"].IsGood);
            var plant = App.Instance.Plant;
            Check(plant.B.WriteCount == 0 && Equals(_host.Engine.Snapshot["Calc.Delta"].Value, 23.5m), "初始液位差");
            await CapturePages();
            await VerifyWrite();
            await VerifyAlarm();
            await VerifyRecipe();
            await VerifyDisconnect();
            File.WriteAllText(file, JsonSerializer.Serialize(new { Pages = _pages.Count, Result = "通过",
                A = plant.A.WriteCount, B = plant.B.WriteCount }));
            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(file, error.ToString());
            Application.Current.Shutdown(1);
        }
    }

    /// <summary>逐页进入实际可视树，切换两种语言并生成可核对的预览。</summary>
    private async Task CapturePages()
    {
        for (var i = 0; i < Menu.Items.Count; i++)
        {
            Menu.SelectedIndex = i;
            await Task.Delay(190);
            Capture("page-" + i);
        }
        Menu.SelectedIndex = 0;
        ChangeLanguage(this, new RoutedEventArgs());
        await Task.Delay(150);
        Check(Heading.Text == "Overview", "语言切换 " + Heading.Text);
        Capture("overview-en");
        ChangeLanguage(this, new RoutedEventArgs());
        var page = (Overview)_pages[0];
        Check(Mugu.SharpHMI.Wpf.Keyboard.Show(page.Draft), "未打开软键盘");
        await Task.Delay(160);
        Capture("keyboard");
        Mugu.SharpHMI.Wpf.Keyboard.Cancel();
        Check(page.Draft.Text == "85.5", "取消后草稿改变");
    }

    /// <summary>通过已绑定的命令模拟取消和确认，保持同一设备与身份链。</summary>
    private async Task VerifyWrite()
    {
        var page = (Overview)_pages[0];
        CheckFill(page.Gauge0, .72);
        CheckFill(page.Gauge1, .485);
        var button = page.Send;
        var slave = App.Instance.Plant.B;
        Check(button.Command.CanExecute(button.CommandParameter), "命令授权");
        _host.ConfirmWrite = _ => false;
        button.Command.Execute(button.CommandParameter);
        Check(slave.WriteCount == 0, "取消后出现写入");
        _host.ConfirmWrite = _ => true;
        button.Command.Execute(button.CommandParameter);
        await Until(() => Equals(_host.Engine.Snapshot["Calc.BHighPercent"].Value, 85.5m));
        Check(slave.WriteCount == 1 && slave.Holdings[40] == 855, "写入地址与次数");
    }

    /// <summary>不仅核对文本，还核对实际填充区域与刻度的比例。</summary>
    private static void CheckFill(System.Windows.Controls.ProgressBar bar, double fraction)
    {
        var indicator = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
        Check(Math.Abs(indicator.ActualWidth / bar.ActualWidth - fraction) < 0.01, "液位高度");
    }

    /// <summary>真实轮询经过触发和恢复延时，消音反馈必须来自离散输入。</summary>
    private async Task VerifyAlarm()
    {
        var alarms = App.Instance.Session.Alarms;
        App.Instance.Plant.SetLevels(72, 960);
        await Until(() => alarms.Open().Any(a => a.Rule.Id == "TankBHigh" && a.Active));
        await Task.Delay(650);
        Capture("alarm");
        var active = alarms.Open().First(a => a.Rule.Id == "TankBHigh");
        var receipt = await _host.Engine.SubmitAsync(_host.Engine.Preview("Set", bit: "PLC_B.MuteRequest"), true);
        Check(receipt.State == WriteState.Readback, "消音命令");
        await Until(() => _host.Engine.Snapshot["PLC_B.Muted"].Value is true);
        alarms.Acknowledge(active.Id, active.Sequence);
        App.Instance.Plant.SetLevels(72, 485);
        await Until(() => alarms.Open().All(a => a.Id != active.Id));
        Menu.SelectedIndex = 1;
        await Task.Delay(200);
        Capture("trend");
        Menu.SelectedIndex = 0;
    }

    /// <summary>两个站分别写入并核对当前有效值。</summary>
    private static async Task VerifyRecipe()
    {
        var recipes = App.Instance.Session.Recipes;
        var draft = recipes.Draft("DualTank")!;
        var next = recipes.Save("DualTank", "双站验收", new Dictionary<string, decimal> { ["BHigh"] = 82, ["Speed"] = 47 }, draft.Edit);
        var version = recipes.Publish("DualTank", next.Edit);
        var preview = recipes.Preview("DualTank", version.Version);
        var rows = await recipes.ApplyAsync(preview.Id);
        Check(rows.Count == 2 && rows.All(x => x.Result.Status == ApplyStatus.Readback), "配方分站结果");
        Check(App.Instance.Plant.A.Holdings[30] == 47 && App.Instance.Plant.B.Holdings[40] == 820, "双站值");
    }

    /// <summary>模拟已执行但网络应答遗失，重连后不会自动重放。</summary>
    private async Task VerifyDisconnect()
    {
        var slave = App.Instance.Plant.B;
        var count = slave.WriteCount;
        slave.DropNextWriteResponse = true;
        var result = await _host.Engine.SubmitAsync(_host.Engine.Preview("ApplyHighLimit", 81m), true);
        Check(result.State == WriteState.Unknown, "未知结果");
        await Until(() => _host.Engine.Snapshot["PLC_B.HighLimit"].IsGood);
        Check(slave.WriteCount == count + 1 && !_host.Engine.CanRequest("ApplyHighLimit"), "重复发送");
    }

    /// <summary>以实际布局输出 PNG，留作桌面布局检查。</summary>
    private void Capture(string name)
    {
        UpdateLayout();
        var image = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(App.Instance.Folder, name + ".png"));
        encoder.Save(stream);
    }

    /// <summary>给真实模拟通信设置短时限，失败立即给出验收项。</summary>
    private static async Task Until(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression("condition")] string? name = null)
    {
        for (int i = 0; i < 100; i++)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException(name);
    }

    /// <summary>断言结果写入验收文件。</summary>
    private static void Check(bool pass, string step)
    {
        if (!pass) throw new InvalidOperationException(step);
    }
}
