using System.ComponentModel;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>原始码和机器文案只供显示，规则身份不依赖翻译和空码。</summary>
public sealed record AlarmDefinition(string Id, string Station, string Address, string Code, string Text, string English)
{
    public string Key => Station + "." + Id;
}

/// <summary>分享活动项与漏采状态，不把未建站或过期当作正常。</summary>
public sealed class SessionState : INotifyPropertyChanged
{
    private readonly Dictionary<string, AlarmDefinition> _messages = [];
    private readonly Dictionary<string, PointAddress> _addresses = [];
    private ProductionSession _session = null!;
    private string[] _points = [];
    private int _unmapped;
    public int Missing { get; private set; }
    public string? Error { get; private set; }
    public User? User { get; private set; }
    public IReadOnlyList<AlarmEvent> Active { get; private set; } = [];
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>只读现场允许核准子集，缺项计入摘要。其他配置错误仍由原规则检查拦截。</summary>
    public void Register(ProductionResources resources, Device device, IEnumerable<AlarmDefinition> alarms,
        IReadOnlyDictionary<string, string>? verified = null)
    {
        foreach (var alarm in alarms)
        {
            if (alarm.Station != device.Id || !_messages.TryAdd(alarm.Id, alarm))
                throw new ProductionException($"告警站点不符或重复 {alarm.Id}");
            var address = verified == null ? alarm.Address : verified.GetValueOrDefault(alarm.Id);
            _addresses.Add(alarm.Id, new(alarm.Address, string.IsNullOrWhiteSpace(address) ? null : address));
            if (verified != null && string.IsNullOrWhiteSpace(address)) { _unmapped++; continue; }
            if (string.IsNullOrWhiteSpace(address)) throw new ProductionException($"缺少告警地址 {alarm.Id}");
            device.Tags.Add(new Tag { Id = alarm.Id, Type = "Bool", Address = address, Access = "ReadOnly" });
            resources.Alarms.Add(new LimitAlarm { Id = alarm.Id, Device = device.Id, Point = alarm.Key,
                MessageKey = alarm.Id, RequireAck = false });
        }
    }

    /// <summary>首个样本到达前显示未采集。</summary>
    internal void Start(ProductionSession session, IEnumerable<LimitAlarm> alarms)
    {
        _session = session;
        _points = alarms.Where(a => !a.Connection).Select(a => a.Point).Distinct().ToArray();
        Missing = _points.Length + _unmapped;
    }

    /// <summary>只在显示内容变化时通知宿主，生产服务仍独立处理每帧。</summary>
    internal void Refresh(IReadOnlyDictionary<string, Mugu.SharpHMI.Sample> frame)
    {
        int missing = _unmapped + _points.Count(key => frame.GetValueOrDefault(key)?.ValidValue == null);
        var active = _session.Alarms.Open();
        var user = _session.CurrentUser;
        var error = _session.StorageError;
        if (Missing == missing && User == user && error == Error && Active.SequenceEqual(active)) return;
        (Missing, User, Active, Error) = (missing, user, active, error);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }

    /// <summary>不同语言共享同一地址与未知状态，原始数字码不能代替说明。</summary>
    public string Message(AlarmEvent alarm, bool english)
    {
        if (!_messages.TryGetValue(alarm.Rule.Id, out var warning)) return AlarmText.Message(alarm, english);
        string text = english && !string.IsNullOrWhiteSpace(warning.English) ? warning.English : warning.Text;
        if (string.IsNullOrWhiteSpace(text.Trim('"')) || int.TryParse(text, out _)) text = "待补文案 · " + warning.Code;
        var state = english ? " (unknown)" : "（状态未知）";
        return $"{_addresses[warning.Id]}   {text}" + (alarm.Unknown ? state : "");
    }

    /// <summary>顶栏与列表以相同文案显示故障和样本缺失。</summary>
    public string Summary(bool english)
    {
        var problem = Error ?? (Missing == 0 ? "" : (english ? "Incomplete samples" : "告警采样不完整") + $" ({Missing})");
        var messages = Active.Select(a => $"{a.Rule.Device}  {Message(a, english)}");
        return string.Join("      ", messages.Prepend(problem).Where(x => x.Length > 0));
    }
}
