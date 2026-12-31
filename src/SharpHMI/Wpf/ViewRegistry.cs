using System.ComponentModel;
using System.Globalization;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Mugu.SharpHMI.Wpf;

/// <summary>每个点位共享一个数据源。WPF 绑定弱订阅，不持有页面和模板实例。</summary>
internal sealed class ViewRegistry
{
    private readonly Dictionary<(string Kind, string Id), ViewValue> _sources = [];
    private readonly Dictionary<string, WriteReceipt> _results = [];
    private HmiEngine? _engine;
    private Dispatcher? _dispatcher;
    private int _queued;
    private Translations? _words;
    internal event Action<IReadOnlyDictionary<string, Sample>>? Refreshed;
    internal IReadOnlyDictionary<string, WriteReceipt> Results => _results;
    internal CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("zh-CN");

    /// <summary>同一应用只安装一套后台通知。</summary>
    internal void Start(HmiEngine engine, Translations? words, Dispatcher dispatcher)
    {
        (_engine, _words, _dispatcher) = (engine, words, dispatcher);
        engine.Changed += Queue;
        engine.Completed += Result;
        Refresh();
    }

    /// <summary>指定文化只影响显示和后续解析，不改线程的区域设置。</summary>
    internal void ChangeCulture(string name)
    {
        Culture = CultureInfo.GetCultureInfo(name);
        Refresh();
    }

    /// <summary>创建时立即取当前快照，保障晚加载页的初始值。</summary>
    internal ViewValue Source(string kind, string id)
    {
        if (_sources.TryGetValue((kind, id), out var value)) return value;
        var next = _sources[(kind, id)] = new ViewValue();
        Update(kind, id, next, _engine?.Snapshot);
        return next;
    }

    /// <summary>合并频繁的 UI 更新，计算和告警订阅仍收到每一批数据。</summary>
    private void Queue(IReadOnlyDictionary<string, Sample> snapshot)
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            _dispatcher?.BeginInvoke(DispatcherPriority.DataBind, Refresh);
    }

    /// <summary>命令结果独立于周期采集刷新。</summary>
    private void Result(WriteReceipt receipt) => _dispatcher?.InvokeAsync(() =>
    {
        if (_engine?.Snapshot.GetValueOrDefault(receipt.Target) is not { } sample || sample.Generation != receipt.Generation) return;
        _results[receipt.Target] = receipt;
        Refresh();
    });

    /// <summary>只在应用调度线程通知原生控件。</summary>
    private void Refresh()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (_engine == null) return;
        var frame = _engine.Snapshot;
        foreach (var (key, source) in _sources.ToArray()) Update(key.Kind, key.Id, source, frame);
        Refreshed?.Invoke(frame);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>无数据时显示占位符。质量、末值和文本分别可绑定。</summary>
    private void Update(string kind, string id, ViewValue source, IReadOnlyDictionary<string, Sample>? frame)
    {
        var english = Culture.TwoLetterISOLanguageName == "en";
        if (kind == "Tr") { source.Assign(_words?.Translate(id, Culture) ?? id); return; }
        if (_engine == null) return;
        var key = _engine.Resolve(id);
        if (kind == "Connection")
        {
            var online = _engine.IsOnline(id);
            source.Assign(online ? english ? "Online" : "在线" : english ? "Offline" : "离线", online, online);
        }
        else if (kind == "WriteResult")
        {
            var result = _results.GetValueOrDefault(key);
            source.Assign(result == null ? "—" : english ? result.State.ToString() : result.Detail, result?.State);
        }
        else if (frame != null && frame.TryGetValue(key, out var point))
        {
            var text = point.IsGood ? Convert.ToString(point.Value, Culture) : "—";
            source.Assign(text ?? "—", point.Value, point.IsGood, point.Error, point.Time, point);
        }
        else source.Assign($"? {id}", null, false, "点位未配置");
    }

    /// <summary>停止后不再向退出中的 Dispatcher 投递。</summary>
    internal void Stop()
    {
        if (_engine == null) return;
        _engine.Changed -= Queue;
        _engine.Completed -= Result;
        _dispatcher = null;
    }
}

/// <summary>可用于 DataTrigger、模板及普通绑定，保留强类型数值。</summary>
public sealed class ViewValue : INotifyPropertyChanged
{
    public string Text { get; private set; } = "—";
    public object? Value { get; private set; }
    public object? ValidValue => IsGood && Quality == PointQuality.Good && !HasGap ? Value : null;
    public bool IsGood { get; private set; }
    public string Error { get; private set; } = "";
    public DateTimeOffset Time { get; private set; }
    public PointQuality Quality { get; private set; }
    public string NativeStatus { get; private set; } = "";
    public DateTimeOffset? SourceUtc { get; private set; }
    public DateTimeOffset? ServerUtc { get; private set; }
    public bool HasGap { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>先更新整条样本再发通知，避免触发器看到部分更新。</summary>
    internal void Assign(string text, object? value = null, bool good = true, string error = "",
        DateTimeOffset time = default, Sample? point = null)
    {
        var unchanged = Text == text && Equals(Value, value) && IsGood == good && Error == error;
        if (point != null)
        {
            var state = (point.Quality, point.NativeStatus, point.SourceUtc, point.ServerUtc, point.HasGap);
            unchanged &= (Quality, NativeStatus, SourceUtc, ServerUtc, HasGap) == state;
            (Quality, NativeStatus, SourceUtc, ServerUtc, HasGap) = state;
        }
        if (unchanged && Time == time) return;
        (Text, Value, IsGood, Error, Time) = (text, value, good, error, time);
        PropertyChanged?.Invoke(this, new(unchanged ? nameof(Time) : ""));
    }
}

/// <summary>应用资源按语言、父文化和默认文化依次回退。</summary>
[ContentProperty(nameof(Languages))]
public sealed class Translations
{
    public string DefaultCulture { get; set; } = "zh-CN";
    public List<Language> Languages { get; } = [];

    /// <summary>缺失翻译时保留稳定键名。</summary>
    public string Translate(string key, CultureInfo culture)
    {
        var order = new[] { culture.Name, culture.Parent.Name, DefaultCulture };
        return order.Select(name => Languages.FirstOrDefault(l => l.Culture == name)?.Phrases
            .FirstOrDefault(p => p.Key == key)?.Text).FirstOrDefault(s => s != null) ?? key;
    }
}

/// <summary>可在 XAML 中声明项目自己的词库。</summary>
[ContentProperty(nameof(Phrases))]
public sealed class Language
{
    public string Culture { get; set; } = "";
    public List<Phrase> Phrases { get; } = [];
}

/// <summary>翻译与显示值分离，切换语言无需改点表。</summary>
public sealed class Phrase
{
    public string Key { get; set; } = "";
    public string Text { get; set; } = "";
}
