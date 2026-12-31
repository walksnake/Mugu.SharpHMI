using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI;

/// <summary>预览与写入共用权限和转换路径，写入期间只独占本站。</summary>
public sealed partial class HmiEngine
{
    private readonly IWritePolicy _policy;
    private readonly Dictionary<string, IPointOperation> _operations;
    private readonly Dictionary<string, PointAction> _actions;
    private readonly Dictionary<string, long> _revisions = [];
    private readonly HashSet<string> _unknown = [];
    private readonly Dictionary<string, object> _busy = [];

    /// <summary>监控仅取得已提交且尚未结束的目标快照，不暴露写凭据。</summary>
    public IReadOnlyDictionary<string, object> PendingWrites
    {
        get { lock (_sync) return new Dictionary<string, object>(_busy); }
    }
    public event Action<WriteReceipt>? Completed;

    /// <summary>验证所有动作包括没有页面引用的动作。</summary>
    private void ValidateActions()
    {
        foreach (var action in _actions.Values)
        {
            action.Target = Resolve(action.Target);
            if (!_tags.TryGetValue(action.Target, out var tag) || tag.Access == "ReadOnly" ||
                !_operations.ContainsKey(action.Operation)) throw new ArgumentException($"无效动作 {action.Id}");
            if (action.Function == "") continue;
            var args = _plan.Parse(action.Args);
            _plan.Validate(action.Function, args.Length);
            foreach (var key in References(args))
                if (!_points.ContainsKey(key)) throw new ArgumentException($"输入点不存在 {key}");
        }
    }

    /// <summary>静态参数不需要纳入确认后的版本检查。</summary>
    private static IEnumerable<string> References(string[] args) =>
        args.Where(a => a != "$input" && !CalculationPlan.Literal(a, out _)).Distinct();

    /// <summary>动态位命令只允许针对布尔点。</summary>
    private PointAction FindAction(string id, string? bit)
    {
        if (bit == null) return _actions.TryGetValue(id, out var a) ? a : throw new ArgumentException($"未知动作 {id}");
        var target = Resolve(bit);
        if (id is not ("Set" or "Reset") || _tags[target].Type != "Bool") throw new ArgumentException("需要布尔点");
        return new() { Id = id, Target = target, Operation = id, Confirm = false, InputType = "Bool" };
    }

    /// <summary>页面当前可用性仅作为提示，服务层在发送前独立检查。</summary>
    public bool CanRequest(string id, string? bit = null)
    {
        lock (_sync)
        {
            try { return Blocked(FindAction(id, bit), true) == null; }
            catch (Exception e) { _log.LogWarning(e, "无法解析命令 {Id}", id); return false; }
        }
    }

    /// <summary>待核实的已发命令禁止再次写入。</summary>
    private string? Blocked(PointAction action, bool checkBusy)
    {
        var key = action.Target;
        var station = _stations[key.Split('.')[0]];
        if (_disposed || !station.Online) return "设备离线";
        if (!station.Device.AllowWrites || _tags[key].Access == "ReadOnly") return "目标只读";
        if (_tags[key].Access != "WriteOnly" && !_points[key].IsGood) return "目标值失效";
        if (_unknown.Contains(key)) return "上次结果未知，请先核对";
        if (checkBusy && _busy.ContainsKey(key)) return "正在写入";
        if (RuleBlock(action) is { } reason) return reason;
        return _policy.Authorize(key, action.Id) ? null : "未授权";
    }

    /// <summary>预览只计算，不发送。直接调用与 XAML 走同一套规则。</summary>
    public WriteTicket Preview(string id, object? input = null, string? bit = null, CultureInfo? culture = null, Guid? requestId = null)
    {
        lock (_sync)
        {
            CheckAge();
            var action = FindAction(id, bit);
            if (Blocked(action, true) is { } error) throw new InvalidOperationException(error);
            var value = action.Operation is "Set" or "Reset" ? true :
                PointValues.ConvertTo(input ?? throw new ArgumentException("需要输入值"), action.InputType, culture);
            return CreateTicket(action, value, requestId);
        }
    }

    /// <summary>持锁捕获原值和所有条件的版本，配对释放也沿用同一审核路径。</summary>
    private WriteTicket CreateTicket(PointAction action, object value, Guid? requestId)
    {
        var key = action.Target;
        var args = _plan.Parse(action.Args);
        var candidate = EvaluateAction(action, args, value);
        var versions = Dependencies(action, args).ToDictionary(k => k, k => _points[k].Version);
        var station = _stations[key.Split('.')[0]];
        var data = new WriteTicket.TicketData(this, action, _policy.Operator, _clock.GetTimestamp(), station.Generation,
            versions, value, _revisions.GetValueOrDefault(key), IdentityVersion);
        return new(data, _points[key].Value, candidate, requestId ?? Guid.NewGuid());
    }

    /// <summary>扩展操作的返回值仍受原始点位类型与范围约束。</summary>
    private object EvaluateAction(PointAction action, string[] args, object input)
    {
        var value = action.Function == "" ? input : _plan.Calculate(action.Function, args, _points, input);
        var tag = _tags[action.Target];
        var candidate = PointValues.Candidate(tag, _operations[action.Operation].CreateCandidate(ApplyRule(action, value)));
        _stations[action.Target.Split('.')[0]].ValidateCandidate(tag, candidate);
        return candidate;
    }

    /// <summary>预览失效、身份变化、同目标先行操作均要求重新预览。</summary>
    private void Recheck(WriteTicket ticket, StationLoop station)
    {
        lock (_sync)
        {
            CheckAge();
            var data = ticket.Data;
            if (Blocked(data.Action, false) is { } error) throw new InvalidOperationException(error);
            if (station.Generation != data.Generation || _policy.Operator != data.User || data.Identity != IdentityVersion ||
                _clock.GetElapsedTime(data.Time).TotalSeconds > 60 || data.Revision != _revisions.GetValueOrDefault(ticket.Target) ||
                data.Versions.Any(pair => _points[pair.Key].Version != pair.Value) ||
                !Equals(ticket.Value, EvaluateAction(data.Action, _plan.Parse(data.Action.Args), data.Input)))
                throw new InvalidOperationException("预览已失效，请重新核对");
            _revisions[ticket.Target] = data.Revision + 1;
        }
    }

    /// <summary>只接受原引擎的未消费凭据。等待采集锁时可安全取消。</summary>
    public Task<WriteReceipt> SubmitAsync(WriteTicket ticket, bool confirmed, CancellationToken token = default) =>
        SubmitCoreAsync(ticket, confirmed, token, false);

    /// <summary>松手可以撤销排队的置位，但不应打断已发送的命令及其回读。</summary>
    public Task<WriteReceipt> SubmitWhileHeldAsync(WriteTicket ticket, CancellationToken held) =>
        ticket.Data.Action.Operation == "Set" && (ticket.Action == "Set" || ticket.Data.Action.Rule?.Kind == "Jog") &&
            !ticket.Confirm ? SubmitCoreAsync(ticket, false, held, true) :
            throw new ArgumentException("只能提交无需二次确认的置位动作。");

    /// <summary>进入站锁后切换到设备生命周期，其他普通动作仍保留原取消语义。</summary>
    private async Task<WriteReceipt> SubmitCoreAsync(WriteTicket ticket, bool confirmed, CancellationToken token, bool hold)
    {
        var started = _clock.GetTimestamp();
        var key = ticket.Target;
        lock (_sync)
        {
            if (ticket.Data.Engine != this || Interlocked.Exchange(ref ticket.Used, 1) != 0 || _disposed ||
                (!hold && ticket.Data.Action is { Rule.Kind: "Jog", Operation: "Set" }) ||
                (ticket.Confirm && !confirmed) || !_busy.TryAdd(key, ticket.Value))
                return new(ticket.Id, key, WriteState.NotSent, "取消、重复或无效的确认");
        }
        var station = _stations[key.Split('.')[0]];
        WriteReceipt result;
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
            await station.EnterAsync(stop.Token).ConfigureAwait(false);
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                result = await ExecuteAsync(ticket, station, hold ? _stop.Token : stop.Token).ConfigureAwait(false);
            }
            finally { station.Leave(); }
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "未发送请求 {Id}", ticket.Id);
            result = new(ticket.Id, key, WriteState.NotSent, e.Message);
        }
        try
        {
            TrackHold(ticket, result);
            return Finish(result with { Driver = station.Device.Driver, Generation = ticket.Generation,
                Quality = Snapshot[key].Quality, Elapsed = _clock.GetElapsedTime(started) });
        }
        finally { lock (_sync) _busy.Remove(key); }
    }

    /// <summary>把不确定性限定在发送之后，禁止自动重试。</summary>
    private async Task<WriteReceipt> ExecuteAsync(WriteTicket ticket, StationLoop station, CancellationToken token)
    {
        var key = ticket.Target;
        var tag = _tags[key];
        Recheck(ticket, station);
        if (_policy is IActionPolicy policy) policy.RecordIntent(ticket.Id, key, ticket.Action, ticket.Data.Identity);
        else _policy.Record(ticket.Id, key, "发送意图");
        token.ThrowIfCancellationRequested();
        DriverWrite response;
        try { response = await station.SendAsync(tag, ticket.Value, ticket.Id, token).ConfigureAwait(false); }
        catch (DriverRejectedException e) { return new(ticket.Id, key, WriteState.Rejected, e.Message); }
        catch (Exception e)
        {
            lock (_sync) _unknown.Add(key);
            station.Fail(e);
            return new(ticket.Id, key, WriteState.Unknown, $"结果未知，请核对 · {e.Message}");
        }
        var detail = $"{response.NativeStatus} {response.Detail}".Trim();
        if (response.State is DriverWriteState.NotSent or DriverWriteState.Rejected)
            return new(ticket.Id, key, response.State == DriverWriteState.NotSent ? WriteState.NotSent :
                WriteState.Rejected, detail) { NativeStatus = response.NativeStatus };
        if (response.State != DriverWriteState.Acknowledged)
        {
            lock (_sync) _unknown.Add(key);
            station.Fail(new IOException(detail));
            return new(ticket.Id, key, WriteState.Unknown, $"结果未知，请核对 · {detail}") { NativeStatus = response.NativeStatus };
        }
        var verified = await VerifyAsync(ticket, station, tag, detail, token).ConfigureAwait(false);
        return verified with { NativeStatus = response.NativeStatus };
    }

    /// <summary>通知与确认前的缓存不能用作独立回读证据。</summary>
    private async Task<WriteReceipt> VerifyAsync(WriteTicket ticket, StationLoop station, Tag tag, string detail, CancellationToken token)
    {
        var key = ticket.Target;
        if (tag.Access == "WriteOnly") return new(ticket.Id, key, WriteState.Acknowledged, $"已应答，无回读 {detail}".Trim());
        try
        {
            await station.PollAsync(token, tag.Id).ConfigureAwait(false);
            var read = Snapshot[key];
            if (read.Generation == ticket.Data.Generation && station.Online && read.ValidValue != null &&
                Equals(PointValues.ConvertTo(read.Value!, tag.Type), ticket.Value))
                return new(ticket.Id, key, WriteState.Readback, $"回读一致 · {ticket.Value} {detail}".Trim());
        }
        catch (Exception e) { station.Fail(e); }
        return new(ticket.Id, key, WriteState.Acknowledged, $"已应答，回读未确认 {detail}".Trim());
    }

    /// <summary>审计或通知异常不改变已经发生的设备结果。</summary>
    private WriteReceipt Finish(WriteReceipt result)
    {
        try { _policy.Record(result.Id, result.Target, result.State.ToString()); }
        catch (Exception e)
        {
            _log.LogError(e, "命令结果记录失败 {Id}", result.Id);
            result = result with { Detail = result.Detail + " · 审计异常" };
        }
        try { Completed?.Invoke(result); }
        catch (Exception e) { _log.LogError(e, "命令通知失败"); }
        return result;
    }

    /// <summary>供诊断页面展示跨重启的未决请求。</summary>
    public bool RequiresReview(string key)
    {
        lock (_sync) return _unknown.Contains(key);
    }

    /// <summary>只写命令没有可用回读，必须由宿主提供独立的核对记录。</summary>
    public bool ReconcileWriteOnly(string key, string evidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evidence);
        lock (_sync)
        {
            if (_disposed || _busy.ContainsKey(key) || !_unknown.Contains(key) || _tags[key].Access != "WriteOnly" ||
                !_policy.Authorize(key, "Reconcile")) return false;
            _policy.Record(Guid.NewGuid(), key, "已人工核对独立反馈 · " + evidence);
            return _unknown.Remove(key);
        }
    }

    /// <summary>明确核对当前可读值后解除锁定，不代替判断历史命令是否生效。</summary>
    public bool Reconcile(string key, long version)
    {
        lock (_sync)
        {
            CheckAge();
            var sample = _points[key];
            if (_disposed || !IsOnline(key.Split('.')[0]) || _busy.ContainsKey(key) || !_unknown.Contains(key) ||
                sample.ValidValue == null || sample.Version != version ||
                sample.ValidValue is not false && _actions.Values.Any(a => a.Target == key && a.Rule?.Kind == "Jog") ||
                !_policy.Authorize(key, "Reconcile")) return false;
            _policy.Record(Guid.NewGuid(), key, "已人工核对当前值");
            _held.Remove(key);
            return _unknown.Remove(key);
        }
    }
}
