namespace Mugu.SharpHMI;

/// <summary>规则同时约束预览和最终发送，客户端不能选择放宽限制。</summary>
public sealed partial class HmiEngine
{
    private readonly HashSet<string> _managed = [];
    private readonly Dictionary<string, WriteTicket> _held = [];
    public long IdentityVersion => (_policy as IActionPolicy)?.IdentityVersion ?? 0;

    /// <summary>拒绝受管点上的旧通用动作及与目标类型不匹配的规则。</summary>
    private void ValidateRules()
    {
        foreach (var action in _actions.Values.Where(a => a.Rule != null))
        {
            var rule = action.Rule!;
            var type = _tags[action.Target].Type;
            var choices = rule.Choices ?? [];
            if (string.IsNullOrWhiteSpace(rule.Scope) || action.Id != rule.Name(action.Target) ||
                rule.Kind is not ("Edit" or "Jog" or "Toggle" or "Select") || type == "String" ||
                _tags[action.Target].Access != "ReadWrite" || (rule.Hide || !rule.Expected) && rule.Condition == null ||
                (type == "Bool") != (rule.Kind is "Jog" or "Toggle") ||
                action.Operation != (rule.Kind == "Jog" ? "Set" : "Write") || action.Function != "" ||
                rule.Min > rule.Max || rule.Factor == 0 || rule.Divisor == 0 ||
                rule.Kind == "Select" && (choices.Length == 0 || choices.Distinct().Count() != choices.Length) ||
                rule.Kind != "Edit" && (rule.Factor != 1 || rule.Divisor != 1) ||
                rule.Kind != "Select" && choices.Length > 0 ||
                rule.Condition != null && (!_tags.TryGetValue(rule.Condition, out var gate) ||
                    gate.Type != "Bool" || gate.Access == "WriteOnly"))
                throw new ArgumentException($"动作声明无效 {action.Id}");
            foreach (int choice in choices) PointValues.ConvertTo(choice, type);
            _managed.Add(action.Target);
        }
        if (_actions.Values.Any(a => a.Rule == null && _managed.Contains(a.Target)))
            throw new ArgumentException("受管点不能另行声明无约束动作");
    }

    /// <summary>按完整点键查找已登记的动作。未指定分组时必须唯一。</summary>
    public string? ActionId(string key, string kind, string? scope = null)
    {
        var entries = _actions.Values.Where(a => a.Target == key && a.Rule?.Kind == kind &&
            (string.IsNullOrEmpty(scope) || a.Rule.Scope == scope)).Take(2).ToArray();
        return entries.Length == 1 ? entries[0].Id : null;
    }

    /// <summary>提供冻结规则的副本，避免外部修改已核准的模式值。</summary>
    public ActionRule? Rule(string id) => _actions.GetValueOrDefault(id)?.Rule is { } rule
        ? rule with { Choices = rule.Choices?.ToArray() } : null;

    /// <summary>释放只允许已配对操作，不再要求启动条件仍成立。</summary>
    private string? RuleBlock(PointAction action)
    {
        if (action.Rule is not { } rule) return _managed.Contains(action.Target) ? "目标必须使用登记动作" : null;
        if (_points[action.Target].ValidValue == null) return "目标值无效";
        if (action.Operation == "Reset") return null;
        if (_held.ContainsKey(action.Target)) return "正在点动";
        if (rule.Condition is string gate && !Equals(_points[gate].ValidValue, rule.Expected)) return "联动未满足";
        return null;
    }

    /// <summary>锁定反转依据，先校验工程范围再换算为原值。</summary>
    private object ApplyRule(PointAction action, object input)
    {
        if (action.Rule is not { } rule || rule.Kind == "Jog") return input;
        if (rule.Kind == "Toggle")
        {
            if (Equals(input, _points[action.Target].ValidValue)) throw new InvalidOperationException("反馈已变化");
            return input;
        }
        decimal value = Convert.ToDecimal(input);
        if (value < rule.Min || value > rule.Max ||
            rule.Kind == "Select" && !rule.Choices!.Any(v => v == value))
            throw new ArgumentOutOfRangeException(nameof(input), "超出允许范围");
        return value * rule.Factor;
    }

    /// <summary>启动联动作为预览依赖，真值变化后恢复也要重新核对。</summary>
    private static IEnumerable<string> Dependencies(PointAction action, string[] args)
    {
        var keys = References(args).Append(action.Target);
        if (action.Operation != "Reset" && action.Rule?.Condition is string condition) keys = keys.Append(condition);
        return keys.Distinct();
    }

    /// <summary>只有实际接纳的按压可以生成一次配对释放，绝不跨站代次复位。</summary>
    public async Task<WriteReceipt> ReleaseAsync(WriteTicket press)
    {
        WriteTicket? release = null;
        var key = press.Target;
        lock (_sync)
        {
            if (_held.GetValueOrDefault(key) != press || Interlocked.Exchange(ref press.Released, 1) != 0)
                throw new InvalidOperationException("无匹配的点动按压");
            if (_stations[key.Split('.')[0]].Generation == press.Generation &&
                press.Data.User == _policy.Operator && press.Data.Identity == IdentityVersion)
            {
                var action = new PointAction { Id = press.Action, Target = key, Rule = press.Data.Action.Rule,
                    Operation = "Reset", InputType = "Bool", Confirm = false };
                release = CreateTicket(action, true, null);
            }
        }
        var result = release == null
            ? new WriteReceipt(Guid.NewGuid(), key, WriteState.NotSent, "点动会话已失效")
            : await SubmitAsync(release, true).ConfigureAwait(false);
        if (result.State == WriteState.Readback) return result;
        lock (_sync) _unknown.Add(key);
        _policy.Record(result.Id, key, "释放待核对");
        return result with { Detail = $"释放待核对 · {result.Detail}" };
    }

    /// <summary>已接纳的置位一直占用目标，未确认的释放保留保护。</summary>
    private void TrackHold(WriteTicket ticket, WriteReceipt receipt)
    {
        if (ticket.Data.Action.Rule?.Kind != "Jog") return;
        lock (_sync)
        {
            if (ticket.Data.Action.Operation == "Set" && receipt.State is WriteState.Acknowledged or WriteState.Readback)
                _held.Add(ticket.Target, ticket);
            if (ticket.Data.Action.Operation == "Reset" && receipt.State == WriteState.Readback)
                _held.Remove(ticket.Target);
        }
    }
}
