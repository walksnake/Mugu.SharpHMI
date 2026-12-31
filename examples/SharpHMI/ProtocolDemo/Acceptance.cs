using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Wpf;

namespace ProtocolDemo;

/// <summary>与人工窗口共用同一引擎、七个回环端和生产存储，不注入伪造的点值。</summary>
internal sealed class Acceptance(HmiEngine engine,ProductionSession session,Plant plant)
{
    private readonly List<string> _checks=[];
    private readonly string[] _ids=HmiResources.Current.Devices.Select(x=>x.Id).ToArray();

    /// <summary>在窗口未显示时对实际 WPF 内容布局和绘制。</summary>
    internal async Task RunAsync(MainWindow window,string folder,bool restart)
    {
        await WaitAsync(()=>_ids.All(engine.IsOnline) && engine.Snapshot.Values.All(s=>s.IsGood),"七站采集");
        if (restart) { VerifyRestart(folder); return; }
        Check(_ids.Length==7 && Convert.ToDecimal(engine.Snapshot["Calc.Delta"].Value)==23.5m,"双罐液位差");
        window.Refresh();
        Render(window,folder);
        foreach(var id in _ids) await WriteAsync(id);
        await NotificationsAsync();
        await DisconnectAsync();
        await RecipeAsync();
        await PendingAsync(window,folder);
        Check(session.Healthy && !session.HistoryGap,"生产记录无缺口");
        var report=new { Result="通过", Stations=_ids.ToDictionary(id=>id,plant.Count), Checks=_checks };
        File.WriteAllText(Path.Combine(folder,"acceptance.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions
        {
            WriteIndented=true, Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }

    /// <summary>留下未决请求供另一个进程从 SQLite 恢复，导出中不得混入身份材料。</summary>
    private async Task PendingAsync(MainWindow window,string folder)
    {
        plant.Siemens.DropNextWriteResponse=true;
        var result=await engine.SubmitAsync(engine.Preview("SetSiemens",89m),true);
        Check(result.State==WriteState.Unknown && session.RequiresReview("Siemens.Limit"),"未决请求持久化");
        window.SaveDiagnostics(folder);
        var text=File.ReadAllText(Path.Combine(folder,"diagnostics.json"));
        using var json=JsonDocument.Parse(text);
        var writes=json.RootElement.GetProperty("Writes");
        var requests=writes.EnumerateArray().ToArray();
        Check(requests.Count(w=>w.GetProperty("Stage").GetString()=="Readback")==11 &&
            requests.Count(w=>w.GetProperty("Stage").GetString()=="NotSent")==1 &&
            requests.Count(w=>w.GetProperty("Stage").GetString()=="Unknown")==2 &&
            requests.Last().GetProperty("Request").GetGuid()==result.Id && !text.Contains(plant.Ua.Reference),"导出脱敏写入证据");
    }

    /// <summary>站点初始化后只检查未决锁，不向重启后的回环站自动补写。</summary>
    private void VerifyRestart(string folder)
    {
        Check(engine.RequiresReview("Siemens.Limit") && !engine.CanRequest("SetSiemens"),"重启保持未决锁");
        Check(_ids.All(id=>plant.Count(id)==0),"重启后未自动补写");
        Check(engine.Reconcile("Siemens.Limit",engine.Snapshot["Siemens.Limit"].Version),"核对新一代当前值");
        File.WriteAllText(Path.Combine(folder,"restart.json"),JsonSerializer.Serialize(new { Result="通过",Checks=_checks }));
    }

    /// <summary>每站取消一次、确认一次，独立检查从站计数和引擎原值。</summary>
    private async Task WriteAsync(string id)
    {
        var cancel=await engine.SubmitAsync(engine.Preview("Set"+id,85.5m),false);
        Check(cancel.State==WriteState.NotSent && plant.Count(id)==0,id+" 取消零发送");
        var result=await engine.SubmitAsync(engine.Preview("Set"+id,85.5m),true);
        Check(result.State==WriteState.Readback && plant.Count(id)==1 && engine.Snapshot[id+".Limit"].Value is (ushort)855,
            $"{id} 单次写入 {result.State} {result.Detail}");
    }

    /// <summary>单点质量不良不能影响同站其他节点。</summary>
    private async Task NotificationsAsync()
    {
        plant.Ads.Level=390;
        plant.Ua.Level=680;
        await WaitAsync(()=>engine.Snapshot["Ads.Level"].Value is (ushort)390 &&
            engine.Snapshot["Ua.Level"].Value is (ushort)680,"ADS 与 UA 变化");
        plant.Ua.SetLevelQuality(0x80000000);
        await WaitAsync(()=>!engine.Snapshot["Ua.Level"].IsGood && engine.Snapshot["Ua.Limit"].IsGood,"UA 单点质量隔离");
        plant.Ua.SetLevelQuality(0);
        await WaitAsync(()=>engine.Snapshot["Ua.Level"].IsGood,"UA 恢复");
    }

    /// <summary>中断 B 站，A 站继续更新，告警必须区分失效与恢复。</summary>
    private async Task DisconnectAsync()
    {
        plant.Siemens.Level=960;
        await WaitAsync(()=>session.Alarms.Open().Any(a=>a.Rule.Id=="Difference" && a.Active),"跨站告警");
        plant.Omron.Words[100]=960;
        await WaitAsync(()=>session.Alarms.Open().Any(a=>a.Rule.Id=="HighB" && a.Active),"B 罐超限");
        var ticket=engine.Preview("SetOmron",87m);
        plant.Omron.Online=false;
        await WaitAsync(()=>!engine.IsOnline("Omron") && !engine.Snapshot["Calc.Delta"].IsGood &&
            session.Alarms.Open().Any(a=>a.Rule.Id=="HighB" && a.Unknown),"断线告警未知");
        Check(_ids.Except(["Omron"]).All(engine.IsOnline),"其他六站在线");
        plant.Omron.Words[100]=485;
        plant.Omron.Online=true;
        plant.Siemens.Level=720;
        await WaitAsync(()=>engine.IsOnline("Omron") && engine.Snapshot["Calc.Delta"].IsGood &&
            session.Alarms.Open().Any(a=>a.Rule.Id=="HighB" && !a.Active),"恢复后重新计算");
        Check((await engine.SubmitAsync(ticket,true)).State==WriteState.NotSent && plant.Omron.WriteCount==1,"旧确认失效");
    }

    /// <summary>第二站执行后丢应答，第三站不能收到写命令，人工核对不允许补发。</summary>
    private async Task RecipeAsync()
    {
        var batch=session.Recipes.Preview("Limits",1);
        plant.Omron.DropNextWriteResponse=true;
        var rows=await session.Recipes.ApplyAsync(batch.Id);
        var states=rows.Select(x=>x.Result.Status).ToArray();
        Check(states.SequenceEqual([ApplyStatus.Readback,ApplyStatus.Unknown,ApplyStatus.NotSent]),
            "配方分项 "+string.Join(",",states));
        await WaitAsync(()=>engine.Snapshot["Omron.Limit"] is { IsGood:true, Value:(ushort)870 },"未知写独立核对");
        Check(!engine.CanRequest("SetOmron") && plant.Omron.WriteCount==2 && plant.Mc.WriteCount==1,"锁定不补发");
        Check(engine.Reconcile("Omron.Limit",engine.Snapshot["Omron.Limit"].Version),"人工解除未决");
        var review=await session.Recipes.ReconcileAsync();
        Check(review.Single().Result.Status==ApplyStatus.Readback && plant.Omron.WriteCount==2,"配方核对未重发");
        var ok=await session.Recipes.ApplyAsync(session.Recipes.Preview("Limits",1).Id);
        Check(ok.Count==3 && ok.All(x=>x.Result.Status==ApplyStatus.Readback),"三站正常配方");
    }

    /// <summary>短时等待真实采集，超时记录各点错误。</summary>
    private async Task WaitAsync(Func<bool> condition,string scenario)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition() && !limit.IsCancellationRequested) await Task.Delay(60);
        Check(condition(),scenario);
    }

    /// <summary>用真实模板渲染，便于复核文字与列宽。</summary>
    private static void Render(MainWindow window,string folder)
    {
        var view=(FrameworkElement)window.Content;
        var size=new Size(1260,760);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var bitmap=new RenderTargetBitmap(1260,760,96,96,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create(Path.Combine(folder,"window.png"));
        encoder.Save(output);
    }

    /// <summary>失败时包含当前采样和原生状态，便于重现。</summary>
    private void Check(bool ok,string scenario)
    {
        if (!ok) throw new InvalidOperationException(scenario+"\n"+string.Join("\n",engine.Snapshot.Select(p=>$"{p.Key} {p.Value}")));
        _checks.Add(scenario);
    }
}
