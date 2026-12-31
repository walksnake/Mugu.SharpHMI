using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI;

/// <summary>按拓扑顺序计算，只传播受影响分支与样本时间跨度。</summary>
internal sealed class CalculationPlan
{
    private readonly Dictionary<string, IPointFunction> _functions;
    private readonly List<(ComputedTag Tag, string[] Args)> _order = [];
    private readonly HmiSettings _settings;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    /// <summary>配置阶段拒绝循环、重名、缺失依赖和参数数量错误。</summary>
    internal CalculationPlan(HmiSettings settings, IEnumerable<IPointFunction> functions,
        IEnumerable<string> keys, ILogger logger, TimeProvider clock)
    {
        (_settings, _logger, _clock) = (settings, logger, clock);
        _functions = functions.ToDictionary(f => f.Id);
        var ready = keys.ToHashSet();
        var pending = settings.Calculations.ToDictionary(c => $"Calc.{c.Id}");
        while (pending.Count > 0)
        {
            var next = pending.FirstOrDefault(p => Parse(p.Value.Args).All(a => Literal(a, out _) || ready.Contains(a)));
            if (next.Value is not { } tag)
                throw new ArgumentException($"点位缺失或计算环路 {string.Join(", ", pending.Keys)}");
            HmiSettings.ValidateName(tag.Id);
            if (tag.MaxAgeMs <= 0 || tag.MaxSkewMs < 0) throw new ArgumentException($"时间限制错误 {tag.Id}");
            var args = Parse(tag.Args);
            Validate(tag.Function, args.Length);
            _order.Add((tag, args));
            ready.Add(next.Key);
            pending.Remove(next.Key);
        }
    }

    /// <summary>小数常量使用固定文化，点位短名仅允许单站。</summary>
    internal string[] Parse(string args) => args.Split(',', StringSplitOptions.TrimEntries)
        .Select(x => x == "$input" || Literal(x, out _) ? x : _settings.Resolve(x)).ToArray();

    /// <summary>避免区域设置影响配置含义。</summary>
    internal static bool Literal(string arg, out decimal value) =>
        decimal.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>使用注册签名拒绝未知函数。</summary>
    internal void Validate(string id, int count)
    {
        if (!_functions.TryGetValue(id, out var function) || function.Arity != count)
            throw new ArgumentException($"函数不存在或参数数量错误 {id}");
    }

    /// <summary>写入路径只使用有效输入，保留各输入版本用于确认后核对。</summary>
    internal object Calculate(string id, string[] args, IReadOnlyDictionary<string, Sample> points, object input)
    {
        var values = args.Select(a => a == "$input" ? input : Literal(a, out var n) ? n :
            points[a].IsGood ? points[a].Value! : throw new InvalidOperationException($"输入失效 {a}")).ToArray();
        return _functions[id].Evaluate(values);
    }

    /// <summary>时效检查即使在没有新采样的情况下也执行。</summary>
    internal void Refresh(Dictionary<string, Sample> points, HashSet<string> changed, long now)
    {
        foreach (var (tag, args) in _order)
        {
            var key = $"Calc.{tag.Id}";
            var old = points[key];
            var expired = old.IsGood && Age(old.Oldest, now) > tag.MaxAgeMs;
            if (!expired && old.Version != 0 && !args.Any(changed.Contains)) continue;
            var next = Evaluate(tag, args, points, now);
            var same = old.Error == next.Error && Equals(old.Value, next.Value) && old.Generation == next.Generation;
            points[key] = next with { Version = same ? old.Version : old.Version + 1 };
            changed.Add(key);
        }
    }

    /// <summary>底层通信缺失或插件计算失败仅使本分支失效。</summary>
    private Sample Evaluate(ComputedTag tag, string[] args, Dictionary<string, Sample> points, long now)
    {
        var inputs = args.Where(points.ContainsKey).Select(k => points[k]).ToArray();
        var oldest = inputs.Select(p => p.Oldest).DefaultIfEmpty(now).Min();
        var newest = inputs.Select(p => p.Newest).DefaultIfEmpty(now).Max();
        if (inputs.Any(p => !p.IsGood)) return new(Error: "来源无效");
        if (Age(oldest, now) > tag.MaxAgeMs) return new(Error: "样本过期");
        if (Age(oldest, newest) > tag.MaxSkewMs) return new(Error: "采样偏差过大");
        try
        {
            var value = PointValues.ConvertTo(Calculate(tag.Function, args, points, 0), tag.Type);
            return new(value, "", oldest, newest, Generation: inputs.Sum(x => x.Generation), Time: _clock.GetUtcNow());
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "点位 {Id} 计算失败", tag.Id);
            return new(Error: e.Message);
        }
    }

    /// <summary>单调时钟避免校时影响新鲜度。</summary>
    private double Age(long from, long to) => _clock.GetElapsedTime(from, to).TotalMilliseconds;
}
