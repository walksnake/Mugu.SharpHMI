using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Mugu.SharpHMI.Slave;
using Mugu.SharpHMI.Wpf;
using Declarations = Mugu.SharpHMI.Wpf.Declarations;

namespace Mugu.SharpHMI.WpfTests;

/// <summary>用实际编译过的 App.xaml 验证宿主生命周期与窗口模板，命令行退出码供定向测试使用。</summary>
public partial class App : Application
{
    private readonly ModbusSlave _slave = new();
    private readonly List<string> _errors = [];
    private HmiResources? _resources;
    private int _checks;
    private int _startups;

    /// <summary>在 Startup 注册代码运行前分配临时回环端口，全程不允许弹出用户对话框。</summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            _resources = HmiResources.Current;
            Check(_slave.ConnectionCount == 0 && Windows.Count == 0, "初始化时不得连接或开窗");
            _resources.Devices.Single().Port = _slave.Port;
            _resources.ConfirmWrite = _ => false;
            _resources.ReportError = _errors.Add;
            _slave.Holdings[40] = 485;
            base.OnStartup(e);
            _startups++;
            await StartAsync_NoView_AcquiresExactlyOnce();
            await Inline_FieldAndDraft_CancelRestoresValue();
            await Jog_ReleaseBeforeAcknowledgment_StopsOnce();
            NumericEditor_SampleChange_RejectsDraft();
            await OpenAsync_TwoWindows_SharesBindingsAndTransport();
            await CloseAsync_LastWindow_KeepsCollecting();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WPF 验收失败。{ex}");
            Shutdown(1);
        }
    }

    /// <summary>点位附加属性与普通宿主共存，原位草稿取消时不能触发回写。</summary>
    private async Task Inline_FieldAndDraft_CancelRestoresValue()
    {
        var field = new TextBox { IsReadOnly = true, Height = 38, VerticalAlignment = VerticalAlignment.Top };
        Declarations.Point.SetKey(field, "Tank.Level");
        Declarations.Point.SetFormat(field, "F2");
        var offset = new TranslateTransform();
        field.RenderTransform = offset;
        var pad = new InlineNumberPad { PageOffset = offset };
        var window = new Window { Width = 620, Height = 680, ShowInTaskbar = false, Left = -10000,
            Content = new Grid { Children = { field, pad } } };
        window.Show();
        await UntilAsync(() => field.Text.StartsWith("485") && InlineNumberPad.Find(field) == pad, "首帧反馈");
        int cancelled = 0;
        Check(pad.Open(field, _ => throw new InvalidOperationException(), () => cancelled++, _errors.Add), "启用原位键盘");
        window.UpdateLayout();
        Check(pad.Editor == field && pad.IsVisible, "原位键盘已显示");
        field.VerticalAlignment = VerticalAlignment.Bottom;
        window.UpdateLayout();
        Check(offset.Y < 0 && field.TranslatePoint(new System.Windows.Point(0, field.ActualHeight), pad).Y < pad.ActualHeight - 285,
            "移动底行字段，给键盘留出下方区域");
        Keyboard.Cancel();
        Check(offset.Y == 0, "键盘取消后恢复原页位置");
        var overlay = new ResourceDictionary { ["Probe.Title"] = "English" };
        HmiResources.Current.SwitchLanguage("en-US", overlay);
        Check(HmiResources.Current.English && Resources.Contains("Probe.Title"), "合并英文资源");
        HmiResources.Current.SwitchLanguage("zh-CN", null);
        Check(!Resources.Contains("Probe.Title"), "语言层可移除");
        Check(pad.Editor == null && !pad.IsVisible && cancelled == 1, "只回退本次输入");
        window.Close();
    }

    /// <summary>提前松开和重复松开都不能丢失在途请求的释放。</summary>
    private async Task Jog_ReleaseBeforeAcknowledgment_StopsOnce()
    {
        var jog = new JogCoordinator();
        int stops = 0;
        var id = Guid.NewGuid();
        var ack = new TaskCompletionSource<WriteReceipt>();
        var task = jog.BeginAsync("A", id, _ => ack.Task, () => { stops++; return ack.Task; });
        jog.End("A", Guid.NewGuid());
        jog.End("A", id);
        jog.End("A", id);
        Check(jog.IsBusy("A") && stops == 0, "等待在途回执");
        ack.SetResult(new(id, "A", WriteState.Readback, ""));
        await task.WaitAsync(TimeSpan.FromSeconds(1));
        Check(!jog.HasActive && stops == 1, "配对释放");
        var rejected = jog.BeginAsync("A", id, _ => Task.FromResult(new WriteReceipt(id, "A", WriteState.Unknown, "")),
            () => { stops++; return ack.Task; });
        Check((await rejected).State == WriteState.Unknown && stops == 1, "未知结果不补写");
    }

    /// <summary>编辑期间的新值只能使草稿过期，不能覆盖输入。</summary>
    private void NumericEditor_SampleChange_RejectsDraft()
    {
        var editor = new NumericEditor { RawType = "UInt16", Minimum = 145, Maximum = 350, WriteFactor = 10 };
        editor.Begin(1500, 7, "150");
        editor.Text = "145";
        Check(editor.Candidate(1500, 7) is ushort and 1450, "保留边界和换算类型");
        try { editor.Candidate(1500, 8); }
        catch (InvalidOperationException) { Check(editor.Text == "145", "草稿未覆盖"); return; }
        throw new InvalidOperationException("未拒绝过期草稿");
    }

    /// <summary>宿主未创建业务页面时也应启动并采样。</summary>
    private async Task StartAsync_NoView_AcquiresExactlyOnce()
    {
        var engine = HmiResources.Current.Engine;
        await UntilAsync(() => engine.IsOnline("Tank") && engine.Snapshot["Calc.Percent"].IsGood, "首个有效样本");
        Check(Windows.Count == 0 && _slave.ConnectionCount == 1, "无窗口时只有一个连接");
        Check(engine.Snapshot["Calc.Percent"].Value is 48.5m, "工程量换算");
        bool rejected = false;
        try { _ = new HmiResources(); }
        catch (InvalidOperationException ex) { rejected = ex.Message.Contains("只能声明"); }
        Check(rejected && ReferenceEquals(_resources, HmiResources.Current), "拒绝重复配置，原应用继续使用");
    }

    /// <summary>两个独立模板实例共享应用状态，同时保留宿主视图模型。</summary>
    private async Task OpenAsync_TwoWindows_SharesBindingsAndTransport()
    {
        var context = new object();
        var first = new Probe(context);
        var second = new Probe(new object());
        await UntilAsync(() => first.Level.Value == 48.5 && second.Display == "48.5", "模板初始值");
        Check(ReferenceEquals(context, first.DataContext), "保持窗口数据上下文");
        Check(first.Unknown.Text.Contains("Missing"), "未定义点位诊断");
        Check(first.Quality.Text=="Good", "有效质量可绑定");
        Check(first.Caption.Text == "液位" && first.Connection.Text == "在线", "中文及连接状态");
        Check(first.Indicator == Colors.Gray, "触发器默认状态");
        Check(first.OnButton.Command.CanExecute(null) && !first.ReadOnlyButton.Command.CanExecute(null), "读写权限");
        await UntilAsync(() => first.HasRow(0, "48.5"), "首次列表绑定");
        await UntilAsync(() => first.HasRow(199, "48.5"), "虚拟化容器回收");
        await ChangeAsync_Culture_RefreshesWindows(first, second);
        await ExecuteAsync_BitCommands_RefreshesTrigger(first, second);
        await ExecuteAsync_ConfirmedValue_OneWrite(first, second);
        Check(_slave.ConnectionCount == 1, "双窗口复用一个连接");
        await DisconnectAsync_LostSamples_DisablesCommands(first, second);
        first.Close();
        second.Close();
    }

    /// <summary>切换文化应命中父文化，再回退到默认词条或键名。</summary>
    private async Task ChangeAsync_Culture_RefreshesWindows(Probe first, Probe second)
    {
        HmiResources.Current.Language = "en-US";
        await UntilAsync(() => first.Caption.Text == "Level" && second.Connection.Text == "Online", "父文化");
        Check(first.Missing.Text == "Unmapped" && second.DefaultText.Text == "回退", "缺失资源回退");
        Check(first.Draft.Text == "85.5" && _slave.WriteCount == 0, "切换语言保留草稿");
    }

    /// <summary>两窗分别执行置位和复位，同时更新 MultiDataTrigger。</summary>
    private async Task ExecuteAsync_BitCommands_RefreshesTrigger(Probe first, Probe second)
    {
        Execute(first.OnButton);
        await UntilAsync(() => first.Indicator == Colors.Green && second.Indicator == Colors.Green, "置位后变色");
        Check(_slave.WriteCount == 1 && _slave.Coils[20], "线圈置位一次");
        // 采样变色可能早于置位回执完成，须等同目标忙碌锁释放后再请求复位。
        await UntilAsync(() => second.OffButton.Command.CanExecute(second.OffButton.CommandParameter), "复位许可");
        Execute(second.OffButton);
        await UntilAsync(() => first.Indicator == Colors.Gray && second.Indicator == Colors.Gray, "复位后变色");
        Check(_slave.WriteCount == 2 && !_slave.Coils[20], "线圈复位一次");
    }

    /// <summary>验证取消、越界、有效确认和重复按下，不依赖人工输入或对话框。</summary>
    private async Task ExecuteAsync_ConfirmedValue_OneWrite(Probe first, Probe second)
    {
        Execute(first.Apply);
        Check(_slave.WriteCount == 2 && _slave.Holdings[40] == 485, "取消写入");
        first.Apply.Command.Execute("101");
        Check(_errors.Count == 1 && _slave.WriteCount == 2, "拒绝越界");
        var approvals = 0;
        HmiResources.Current.ConfirmWrite = ticket =>
        {
            approvals++;
            return ticket.Target == "Tank.Level" && Convert.ToInt32(ticket.Value) == 855;
        };
        Execute(first.Apply);
        if (!first.Apply.Command.CanExecute("85.5")) first.Apply.Command.Execute("85.5");
        await UntilAsync(() => second.Display == "85.5" && first.Result.Text == "Readback", "写入及读回");
        Check(approvals == 1 && _slave.WriteCount == 3 && _slave.Holdings[40] == 855, "确认后只写一次");
        Check(_errors.Count == 1, "无额外命令错误");
        await UntilAsync(() => first.HasRow(0, "85.5"), "列表重新显示时刷新");
    }

    /// <summary>离线时即使保留数值也要有明确的失效提示。</summary>
    private async Task DisconnectAsync_LostSamples_DisablesCommands(Probe first, Probe second)
    {
        _slave.Online = false;
        await UntilAsync(() => first.Connection.Text == "Offline" && !second.Level.IsEnabled, "断线后失效");
        Check(!first.Apply.Command.CanExecute("50") && !second.OnButton.Command.CanExecute(null), "断线禁写");
        Check(second.Display == "—", "失效文本占位");
        Check(second.Quality.Text=="Bad", "计算质量随来源失效");
        _slave.Online = true;
        await UntilAsync(() => first.Connection.Text == "Online" && second.Level.IsEnabled, "恢复后重新订阅");
        Check(first.Apply.Command.CanExecute("50") && _slave.WriteCount == 3, "重连不重发");
    }

    /// <summary>最后一个页面关闭后，全局采集器继续运行，重新开窗读取最新值。</summary>
    private async Task CloseAsync_LastWindow_KeepsCollecting()
    {
        int count = _slave.ConnectionCount;
        _slave.Holdings[40] = 320;
        await UntilAsync(() => HmiResources.Current.Engine.Snapshot["Calc.Percent"].Value is 32m, "无窗口重新采集");
        Check(Windows.Count == 0, "窗口已卸载");
        var reopened = new Probe(new object());
        await UntilAsync(() => reopened.Level.Value == 32, "新窗口当前快照");
        Check(count == _slave.ConnectionCount && _slave.WriteCount == 3, "重开不重连、不写入");
        reopened.Close();
    }

    /// <summary>模拟按钮的参数传递，仍由库的 ICommand 决定是否可执行。</summary>
    private static void Execute(Button button)
    {
        if (!button.Command.CanExecute(button.CommandParameter)) throw new InvalidOperationException($"不可执行 {button.Name}");
        button.Command.Execute(button.CommandParameter);
    }

    /// <summary>等待有限次数的调度线程刷新，超时报告最接近的失败点。</summary>
    private async Task UntilAsync(Func<bool> ready, string name)
    {
        for (int i = 0; i < 50; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (ready()) { Check(true, name); return; }
            await Task.Delay(30);
        }
        string state = string.Join(" / ", Windows.OfType<Probe>().Select(p =>
            $"{p.Level.Value} | {p.Display} | {p.Caption.Text} | {p.Connection.Text} | {p.Indicator} | {p.Result.Text} " +
            $"{p.Level.GetBindingExpression(ProgressBar.ValueProperty)?.ParentBinding.Path.Path} " +
            $"{p.Level.GetBindingExpression(ProgressBar.ValueProperty)?.Status} {p.Level.IsEnabled} " +
            $"{p.Level.GetBindingExpression(ProgressBar.ValueProperty)?.DataItem?.GetType()} " +
            $"{HmiResources.Current.Engine.Snapshot["Calc.Percent"].Value?.GetType()}"));
        throw new TimeoutException($"等待 {name} 超时，界面错误 {string.Join("、", _errors)}。窗口状态 {state}");
    }

    /// <summary>校验失败时让命令行入口以非零状态退出。</summary>
    private void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException(name);
        _checks++;
    }

    /// <summary>退出回调后核对资源表已清空、原引擎不可再接受请求。</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            base.OnExit(e);
            if (e.ApplicationExitCode != 0) return;
            bool missing = false;
            try { _ = HmiResources.Current; }
            catch (InvalidOperationException ex) { missing = ex.Message.Contains("注册"); }
            Check(missing && _startups == 1, "应用级清理");
            Check(!_resources!.Engine.CanRequest("LevelSet"), "退出禁写");
            Console.WriteLine($"通过 SharpHMI 编译宿主验收，{_checks} 项断言。");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"WPF 退出失败。{ex}");
            e.ApplicationExitCode = 1;
        }
        finally { _slave.Dispose(); }
    }
}
