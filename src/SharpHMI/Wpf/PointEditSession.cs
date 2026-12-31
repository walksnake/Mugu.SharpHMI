using System.Globalization;

namespace Mugu.SharpHMI.Wpf;

/// <summary>草稿记录编辑开始时的采样和身份，不能用新一轮采样替换原始依据。</summary>
internal sealed class PointEditSession(HmiEngine engine, string key, string id, ActionRule rule)
{
    private readonly Sample _sample = engine.Snapshot[key];
    private readonly long _identity = engine.IdentityVersion;
    private readonly long? _condition = rule.Condition is string gate ? engine.Snapshot[gate].Version : null;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    /// <summary>对预览前后的状态都做核对，后续排队时的变动交给引擎拒绝。</summary>
    internal async Task CommitAsync(string text)
    {
        var value = NumericEditor.Parse(text, _culture);
        var ticket = engine.Preview(id, value);
        var snapshot = engine.Snapshot;
        if (snapshot[key].Version != _sample.Version || ticket.Generation != _sample.Generation ||
            !Equals(_sample.ValidValue, ticket.Original) || engine.IdentityVersion != _identity ||
            rule.Condition is string gate && snapshot[gate].Version != _condition)
            throw new InvalidOperationException("设备值或操作条件已变化，请重新核对。");
        var result = await engine.SubmitAsync(ticket, true);
        if (result.State != WriteState.Readback) throw new InvalidOperationException(result.Detail);
    }
}
