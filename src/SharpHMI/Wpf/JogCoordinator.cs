namespace Mugu.SharpHMI.Wpf;

/// <summary>按物理目标配对按下和释放。调用者在同一 UI 线程提供唯一的按压标识。</summary>
public sealed class JogCoordinator
{
    private readonly Dictionary<string, Hold> _active = [];
    /// <summary>同一目标在多个页面上只能存在一组配对请求。</summary>
    public bool IsBusy(string target) => _active.ContainsKey(target);
    public bool HasActive => _active.Count != 0;

    /// <summary>绑定登记的点动动作，由引擎控制配对和跨入口互斥。</summary>
    public Task<WriteReceipt> BeginActionAsync(HmiEngine engine, string action, Guid press)
    {
        var set = engine.Preview(action);
        return BeginAsync(set.Target, press, token => engine.SubmitWhileHeldAsync(set, token),
            () => engine.ReleaseAsync(set));
    }

    /// <summary>实际触发时重新预览，释放不得跨越按下时的站会话。</summary>
    public Task<WriteReceipt> BeginAsync(HmiEngine engine, string target, Guid press)
    {
        var set = engine.Preview("Set", bit: target);
        return BeginAsync(set.Target, press, token => engine.SubmitWhileHeldAsync(set, token), () =>
        {
            var reset = engine.Preview("Reset", bit: set.Target);
            if (reset.Generation != set.Generation) throw new InvalidOperationException("会话已切换，释放未确认。");
            return engine.SubmitAsync(reset, true);
        });
    }

    /// <summary>允许宿主提供独立的握手动作。已提交的置位先等明确回执，再消费释放意图。</summary>
    public async Task<WriteReceipt> BeginAsync(string target, Guid press,
        Func<CancellationToken, Task<WriteReceipt>> start, Func<Task<WriteReceipt>> stop)
    {
        using var hold = new Hold(press);
        if (press == Guid.Empty || !_active.TryAdd(target, hold))
            throw new InvalidOperationException("点动请求无效或该目标正在操作。");
        try
        {
            var result = await start(hold.Queue.Token);
            if (result.State is not (WriteState.Readback or WriteState.Acknowledged)) return result;
            await hold.Released.Task;
            return await stop();
        }
        finally { _active.Remove(target); }
    }

    /// <summary>重复或迟到的释放不会影响新的按压。</summary>
    public void End(string target, Guid press)
    {
        if (!_active.TryGetValue(target, out var hold) || hold.Id != press) return;
        if (hold.Released.TrySetResult()) hold.Queue.Cancel();
    }

    /// <summary>每次按压单独维护排队取消与释放信号，不让控件卸载丢失在途结果。</summary>
    private sealed class Hold(Guid id) : IDisposable
    {
        internal Guid Id => id;
        internal CancellationTokenSource Queue { get; } = new();
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>等待配对操作结束后才释放取消来源。</summary>
        public void Dispose() => Queue.Dispose();
    }
}
