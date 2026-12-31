using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Wpf;
using Point = Mugu.SharpHMI.Sample;

namespace ProtocolDemo;

/// <summary>界面仅展示引擎快照。模拟端只用于工况注入和独立写次数对照。</summary>
public partial class MainWindow : Window
{
    private readonly HmiEngine _engine;
    private readonly ProductionSession _session;
    private readonly Plant _plant;
    private readonly Diagnostics _diagnostics;
    private readonly DispatcherTimer _timer=new() { Interval=TimeSpan.FromMilliseconds(250) };
    private readonly Queue<string> _history = new();
    private static readonly string[] Names = ["A 罐 · S7 Classic","B 罐 · FINS/UDP","三菱 MC · 3E","三菱 SLMP · 4E",
        "TwinCAT ADS","OPC UA","Modbus TCP"];
    private readonly List<Device> _devices;
    private Device Current => _devices[Stations.SelectedIndex];
    private WriteTicket? _ticket;
    private RecipePreview? _batch;
    private TargetResult? _difference;
    private bool _drop;
    private bool _busy;
    private long _shownVersion;

    /// <summary>列表位置保持稳定，触屏选择期间不重建数据源。</summary>
    internal MainWindow(HmiEngine engine,ProductionSession session,Plant plant)
    {
        (_engine,_session,_plant)=(engine,session,plant);
        _diagnostics=new Diagnostics(engine);
        _devices=HmiResources.Current.Devices.ToList();
        InitializeComponent();
        Stations.ItemsSource=Names.Select((n,i)=>new StationRow(n)).ToArray();
        Stations.SelectedIndex=0;
        _timer.Tick+=(_,_)=>Refresh();
        Closed+=(_,_)=>_timer.Stop();
        _timer.Start();
        Note("本机仿真已启动");
        Refresh();
    }

    /// <summary>只把有效样本显示为数值，故障时保留错误提示。</summary>
    internal void Refresh()
    {
        var points=_engine.Snapshot;
        int online=_devices.Count(d=>_engine.IsOnline(d.Id));
        Health.Text=$"本机仿真     /     {online} 站在线，共 {_devices.Count} 站";
        TankA.Text=StationRow.Format(points["Siemens.Level"]);
        TankB.Text=StationRow.Format(points["Omron.Level"]);
        var delta=points["Calc.Delta"];
        Delta.Text=delta.IsGood ? $"{delta.Value:0.0} 个百分点" : "—";
        for(int i=0;i<_devices.Count;i++)
        {
            var id=_devices[i].Id;
            ((StationRow)Stations.Items[i]).Update(points[id+".Level"],points[id+".Limit"],
                _engine.IsOnline(id),_engine.RequiresReview(id+".Limit"),_plant.Count(id));
        }
        var limit=points[Current.Id+".Limit"];
        _shownVersion=limit.Version;
        Evidence.Text=$"会话 {limit.Generation}   /   上限原值 {(limit.IsGood ? limit.Value : "—")}   /   {limit.Quality}  {limit.NativeStatus} {limit.Error}";
        var alarms=_session.Alarms.Open();
        Alarm.Text=alarms.Count==0 ? "无未结告警" : string.Join("    ",alarms.Take(3).Select(Describe));
    }

    /// <summary>质量无效时不显示恢复。</summary>
    private static string Describe(AlarmEvent item)
    {
        string label=item.Rule.Id switch { "HighA"=>"A 罐超限","HighB"=>"B 罐超限","Difference"=>"液位差高",_=>"B 站断线" };
        return label+(item.Unknown ? " · 未知" : !item.Active ? " · 已恢复" : item.Acknowledged!=null ? " · 已确认" : "");
    }

    /// <summary>目标变化立即废弃旧预览。</summary>
    private void Selected(object sender,SelectionChangedEventArgs e)
    {
        if (Stations.SelectedIndex<0) return;
        Target.Text=Names[Stations.SelectedIndex]+"   /   上限";
        Address.Text=(Current.Tags[1].Address is {Length:>0} s ? s : "HoldingRegister 1")+"    ·    1.0 – 100.0 %";
        Clear("输入上限百分比后预览。确认后只发一次，按应答和独立回读分别判定。");
        Refresh();
    }

    /// <summary>每次改值都需要新的确认凭据。</summary>
    private void Edited(object sender,TextChangedEventArgs e)
    {
        if (_ticket!=null) Clear("输入已修改，请重新预览。");
    }

    /// <summary>显示工程值与真正发出的原始值。</summary>
    private void PreviewOne(object sender,RoutedEventArgs e) => Guard(()=>
    {
        _ticket=_engine.Preview("Set"+Current.Id,Input.Text);
        Detail.Text=$"{_ticket.Target}    原值 {_ticket.Original} → {_ticket.Value}\n目标 {Input.Text} %    ·    等待确认";
    });

    /// <summary>普通配方共享预览服务。</summary>
    private void Recipe(object sender,RoutedEventArgs e) => PreviewRecipe(false);

    /// <summary>故障注入只能在确认下发时生效。</summary>
    private void FaultRecipe(object sender,RoutedEventArgs e) => PreviewRecipe(true);

    /// <summary>提前标注丢应答的站点，避免误解为整批事务。</summary>
    private void PreviewRecipe(bool drop) => Guard(()=>
    {
        _batch=_session.Recipes.Preview("Limits",1);
        _drop=drop;
        Detail.Text=(drop ? "B 站将丢失写应答，后续停止\n" : "三站串行下发，原始值如下\n")+
            string.Join("\n",_batch.Changes.Select(x=>$"{x.Field.Label}    {x.Preview.Original} → {x.Preview.Encoded}"));
    });

    /// <summary>校验异常留在当前窗口，确认按钮保持不可用。</summary>
    private void Guard(Action action)
    {
        if (_busy) return;
        Clear("");
        try { action(); SendButton.IsEnabled=CancelButton.IsEnabled=_ticket!=null || _batch!=null; }
        catch(Exception ex) { Clear(ex.Message); Note(ex.Message); }
    }

    /// <summary>取消不调用发送。</summary>
    private void Cancel(object sender,RoutedEventArgs e) => Clear("已取消，未发送。");

    /// <summary>预览只消费一次，避免连续触控重复发送。</summary>
    private void Clear(string message)
    {
        _ticket=null;
        _batch=null;
        _difference=null;
        _drop=false;
        SendButton.Content="确认下发";
        Detail.Text=message;
        SendButton.IsEnabled=CancelButton.IsEnabled=false;
    }

    /// <summary>将分项结果与原始站点对应。</summary>
    private async void Send(object sender,RoutedEventArgs e)
    {
        if (_busy) return;
        var (ticket,batch,drop,difference)=(_ticket,_batch,_drop,_difference);
        Clear("等待设备应答…");
        _busy=true;
        Stations.IsEnabled=false;
        try
        {
            if (difference?.Observation is { } observed)
            {
                _session.Recipes.AcceptDifference(difference.Key,observed);
                Clear("已登记当前值不同，原请求仍无成功证据。未重发。");
                Note("配方差异已人工审核");
            }
            if (ticket!=null)
            {
                var receipt=await _engine.SubmitAsync(ticket,true);
                Detail.Text=$"{receipt.Target}   {receipt.State}\n{receipt.Detail}";
                Note($"{receipt.Target}   {receipt.State}");
            }
            if (batch!=null) await ApplyAsync(batch,drop);
        }
        catch(Exception ex) { Clear(ex.Message); Note(ex.Message); }
        finally { _busy=false; Stations.IsEnabled=true; Refresh(); }
    }

    /// <summary>无论预检是否通过，故障开关都不泄露到下一次命令。</summary>
    private async Task ApplyAsync(RecipePreview batch,bool drop)
    {
        _plant.Omron.DropNextWriteResponse=drop;
        try
        {
            var rows=await _session.Recipes.ApplyAsync(batch.Id);
            Detail.Text=string.Join("\n",rows.Select(x=>$"{x.Change.Field.Label}    {x.Result.Status}"));
            foreach(var row in rows) Note($"{row.Change.Preview.Target}   {row.Result.Status}");
        }
        finally { _plant.Omron.DropNextWriteResponse=false; }
    }

    /// <summary>仅在用户已看到相同版本的当前值时解除目标锁，另行核对配方记录。</summary>
    private async void Review(object sender,RoutedEventArgs e)
    {
        if (_busy) return;
        Clear("");
        _busy=true;
        try
        {
            var key=Current.Id+".Limit";
            if (_engine.RequiresReview(key) && !_engine.Reconcile(key,_shownVersion))
                throw new InvalidOperationException("请等待有效新值，再次核对。");
            if (_session.Recipes.Results(true).Any(x=>_engine.RequiresReview(x.Change.Preview.Target)))
                throw new InvalidOperationException("请先选中标有待核对的站，核对上限原值。");
            var results=await _session.Recipes.ReconcileAsync();
            _difference=results.FirstOrDefault(r=>r.Pending && r.Change.Preview.Target==key && r.Observation!=null);
            Detail.Text=results.Count==0 ? $"{key} 无未决配方" : string.Join("\n",results.Select(x=>x.Result.Detail));
            if (_difference!=null)
            {
                Detail.Text+="\n复核后可登记差异。此操作不发送写入。";
                SendButton.Content="确认差异";
                SendButton.IsEnabled=CancelButton.IsEnabled=true;
            }
            Note($"{key} 已核对，未重发");
        }
        catch(Exception ex) { Clear(ex.Message); Note(ex.Message); }
        finally { _busy=false; }
    }

    /// <summary>改变 A 罐液位，触发单点与跨站告警。</summary>
    private void High(object sender,RoutedEventArgs e) => _plant.Siemens.Level=960;
    /// <summary>断线前可注入 B 罐高液位，检验来源失效。</summary>
    private void HighB(object sender,RoutedEventArgs e) => _plant.Omron.Words[100]=960;
    /// <summary>恢复后仍须确认未闭环告警。</summary>
    private void Normal(object sender,RoutedEventArgs e)
    {
        _plant.Siemens.Level=720;
        _plant.Omron.Words[100]=485;
    }

    /// <summary>只导出脱敏的结构化数据。</summary>
    private void Export(object sender,RoutedEventArgs e) => Guard(()=>
    {
        _diagnostics.Save(System.IO.Path.Combine(AppContext.BaseDirectory,"data"));
        Note("已导出 data/diagnostics.json");
    });

    /// <summary>自动验收使用同一导出路径和字段。</summary>
    internal void SaveDiagnostics(string folder) => _diagnostics.Save(folder);
    /// <summary>触发真实 UDP 超时。</summary>
    private void Link(object sender,RoutedEventArgs e)
    {
        _plant.Omron.Online=!_plant.Omron.Online;
        LinkButton.Content=_plant.Omron.Online ? "断开 B 站" : "恢复 B 站";
    }
    /// <summary>由两个服务端主动产生变化。</summary>
    private void Notify(object sender,RoutedEventArgs e)
    {
        _plant.Ads.Level=(ushort)(_plant.Ads.Level==610 ? 390 : 610);
        _plant.Ua.Level=(ushort)(_plant.Ua.Level==435 ? 680 : 435);
    }
    /// <summary>逐个核对当前可见的告警序号。</summary>
    private void Ack(object sender,RoutedEventArgs e) => Guard(()=>
    {
        foreach(var a in _session.Alarms.Open().Take(3).Where(a=>a.Acknowledged==null))
            _session.Alarms.Acknowledge(a.Id,a.Sequence);
        Note("已确认当前告警");
    });

    /// <summary>完整操作记录由生产会话写入 SQLite。</summary>
    private void Note(string text)
    {
        _history.Enqueue($"{DateTime.Now:HH:mm:ss}    {text}");
        if (_history.Count>3) _history.Dequeue();
        History.Text=string.Join("\n",_history.Reverse());
    }
}
