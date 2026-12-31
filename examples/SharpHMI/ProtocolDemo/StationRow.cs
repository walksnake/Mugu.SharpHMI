using System.ComponentModel;
using Mugu.SharpHMI;

namespace ProtocolDemo;

/// <summary>显示质量与实际发送次数，使相同值的重复写入可见。</summary>
internal sealed class StationRow(string name) : INotifyPropertyChanged
{
    public string Name => name;
    public string Level { get; private set; } = "";
    public string Limit { get; private set; } = "";
    public decimal Bar { get; private set; }
    public string Status { get; private set; } = "";
    public string Ink => Status=="在线" ? "#00766E" : "#A53D16";
    public int Count { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>站级连接和目标质量分别判断。</summary>
    internal void Update(Sample level,Sample limit,bool online,bool pending,int count)
    {
        string status=pending ? "待核对" : !online ? "离线" : !level.IsGood || !limit.IsGood ? "点异常" : "在线";
        var next=(Format(level),Format(limit),status,count);
        if ((Level,Limit,Status,Count)==next) return;
        (Level,Limit,Status,Count)=next;
        Bar=level.IsGood ? Convert.ToDecimal(level.Value) : 0;
        PropertyChanged?.Invoke(this,new(null));
    }

    /// <summary>模拟站统一以千分数存储液位。</summary>
    internal static string Format(Sample point) => point.IsGood ? $"{Convert.ToDecimal(point.Value)/10:0.0} %" : "—";
}
