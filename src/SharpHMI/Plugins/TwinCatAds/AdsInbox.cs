namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>容纳独立 SDK 回调与站点读取间的有限事件，溢出或乱序要明确给出缺口。</summary>
internal sealed class AdsInbox(int capacity)
{
    private readonly Queue<(uint Handle, string Id, DateTimeOffset Time)> _pending = [];
    private readonly Dictionary<uint, DateTimeOffset> _last = [];
    private bool _overflow;

    /// <summary>仅复制句柄和事件时间，绝不在 SDK 回调上等待设备 I/O。</summary>
    public void Offer(uint handle, string id, DateTimeOffset time)
    {
        lock (_pending)
        {
            if (_pending.Count == capacity) _overflow = true;
            else _pending.Enqueue((handle, id, time));
        }
    }

    /// <summary>先核对当前句柄，再按该通知句柄自身的时间检查是否倒退。</summary>
    public (HashSet<string> Ids, bool Gap) Take(Dictionary<string, BoundField> bindings)
    {
        lock (_pending)
        {
            var ids = new HashSet<string>();
            var gap = _overflow;
            _overflow = false;
            while (_pending.TryDequeue(out var notice))
            {
                if (!bindings.TryGetValue(notice.Id, out var field) || field.Subscription != notice.Handle) continue;
                if (_last.TryGetValue(notice.Handle, out var last) && notice.Time < last) gap = true;
                _last[notice.Handle] = notice.Time;
                ids.Add(notice.Id);
            }
            return (ids, gap);
        }
    }
}
