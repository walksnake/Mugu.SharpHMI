using System.Windows.Markup;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>将 XAML 配置与运行时不可变的告警定义隔离。</summary>
public sealed class LimitAlarm
{
    public string Id { get; set; } = "";
    public string Device { get; set; } = "";
    public string Point { get; set; } = "";
    public string? HighPoint { get; set; }
    public string MessageKey { get; set; } = "";
    public decimal High { get; set; } = 1;
    public decimal Deadband { get; set; }
    public int OnDelayMs { get; set; }
    public int OffDelayMs { get; set; }
    public bool Connection { get; set; }
    public string Severity { get; set; } = "High";
    public string Group { get; set; } = "Default";
    public bool RequireAck { get; set; } = true;
    public decimal? FaultCode { get; set; }
    public int Revision { get; set; } = 1;

    /// <summary>在第一次采集前明确拒绝无法解析的地址。</summary>
    internal AlarmRule CreateRule(HmiResources app)
    {
        var points = app.Devices.SelectMany(d => d.Tags.Select(t => $"{d.Id}.{t.Id}"))
            .Concat(app.Calculations.Select(c => $"Calc.{c.Id}")).ToHashSet();
        if (app.Devices.All(d => d.Id != Device) || (!Connection && !points.Contains(Point)) ||
            HighPoint != null && !points.Contains(HighPoint)) throw new ProductionException($"告警点位不存在 {Id}");
        return new(Id, Device, Point, MessageKey, HighPoint, High, OnDelayMs, OffDelayMs)
        {
            Group = Group, Severity = Severity, Revision = Revision, Deadband = Deadband, RequireAck = RequireAck,
            Connection = Connection, FaultCode = FaultCode
        };
    }
}

/// <summary>按动作名引用共享的写入候选计算与确认策略。</summary>
[ContentProperty(nameof(Fields))]
public sealed class RecipeSchema
{
    public string Id { get; set; } = "";
    public int Revision { get; set; } = 1;
    public bool AtomicPerStation { get; set; }
    public List<RecipeParameter> Fields { get; } = [];

    /// <summary>拒绝未声明动作，避免在操作员确认时才发现不可用。</summary>
    internal RecipeDefinition CreateDefinition(HmiResources app)
    {
        if (Fields.Any(f => app.Actions.All(a => a.Id != f.ApplyAction))) throw new ProductionException($"配方动作缺失 {Id}");
        var fields = Fields.Select(f => new RecipeField(f.Id, f.Label, f.Unit, f.ApplyAction, f.Minimum, f.Maximum,
            f.DecimalPlaces, f.EnglishLabel)).ToArray();
        return new(Id, Revision, fields, AtomicPerStation);
    }
}

/// <summary>使用工程单位表达范围和小数位。</summary>
public sealed class RecipeParameter
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string? EnglishLabel { get; set; }
    public string Unit { get; set; } = "";
    public string ApplyAction { get; set; } = "";
    public decimal Minimum { get; set; }
    public decimal Maximum { get; set; }
    public int DecimalPlaces { get; set; }
}
