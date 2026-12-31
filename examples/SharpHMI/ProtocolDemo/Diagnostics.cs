using System.IO;
using System.Text.Json;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Wpf;

namespace ProtocolDemo;

/// <summary>只保留本次验收最近的命令证据，不导出选项、点值、异常文本或身份材料。</summary>
internal sealed class Diagnostics
{
    private readonly HmiEngine _engine;
    private readonly Queue<object> _writes=[];

    /// <summary>引擎与验收窗口拥有相同生命周期。</summary>
    internal Diagnostics(HmiEngine engine)
    {
        _engine=engine;
        engine.Completed+=Record;
    }

    /// <summary>原始状态仅允许有限长的数字状态码，过滤第三方返回的诊断文本。</summary>
    private static string Code(string status)
    {
        var first=status.Split(' ').FirstOrDefault(x=>x.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) ?? "";
        return first.Length is >=3 and <=10 && first.StartsWith("0x",StringComparison.OrdinalIgnoreCase)
            && first.Skip(2).All(Uri.IsHexDigit) ? first : "";
    }

    /// <summary>记录发送结果，独立回读成功也保留原始写状态。</summary>
    private void Record(WriteReceipt r)
    {
        lock(_writes)
        {
            if (_writes.Count>=256) _writes.Dequeue();
            _writes.Enqueue(new { Utc=DateTimeOffset.UtcNow,Station=r.Target.Split('.')[0],r.Driver,r.Generation,
                Request=r.Id,r.Target,ElapsedMs=r.Elapsed.TotalMilliseconds,Quality=r.Quality.ToString(),
                NativeStatus=Code(r.NativeStatus),Stage=r.State.ToString() });
        }
    }

    /// <summary>一次性捕获站点快照，避免导出时逐点拉取造成阻塞。</summary>
    internal void Save(string folder)
    {
        var snapshot=_engine.Snapshot;
        var points=HmiResources.Current.Devices.SelectMany(d=>d.Tags.Select(t=>
        {
            var p=snapshot[d.Id+"."+t.Id];
            return new { Station=d.Id,d.Driver,Point=t.Id,p.Generation,Quality=p.Quality.ToString(),
                NativeStatus=Code(p.NativeStatus),p.HasGap,p.Time,p.SourceUtc,p.ServerUtc };
        })).ToArray();
        object[] writes;
        lock(_writes) writes=_writes.ToArray();
        var report=new { Points=points,Writes=writes };
        File.WriteAllText(Path.Combine(folder,"diagnostics.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    }
}
