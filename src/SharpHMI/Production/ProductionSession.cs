namespace Mugu.SharpHMI.Production;

/// <summary>由应用持有生产服务，切页不会中止告警、采样或尚在核对的下发。</summary>
public sealed class ProductionSession : IDisposable
{
    private readonly IProductionStore store;
    private readonly ProductionOptions options;
    private readonly IUserDirectory users;
    private static readonly User Guest = new("—", Role.Viewer, false);
    private volatile User current = Guest;
    private readonly System.Diagnostics.TraceSource diagnostics = new("SharpHMI.Production", System.Diagnostics.SourceLevels.Error);
    private long identityVersion;
    private long? sampled;
    private int samples;
    private bool disposed;
    private readonly object gate = new();
    private readonly object identityGate = new();
    private readonly List<Fault> faults = [];
    private readonly HashSet<string> activeGaps = [];
    private readonly Dictionary<string, Change> pendingGaps = [];

    public AlarmService Alarms { get; }
    public RecipeService Recipes { get; }
    public RecordsService Records { get; }
    public bool Healthy => StorageError == null;
    public string? StorageError { get; private set; }
    public bool HistoryGap { get; private set; }
    public bool CanWrite => Healthy && CurrentUser is { Enabled: true, Role: >= Role.Operator };
    public bool IsAdmin => Healthy && CurrentUser is { Enabled: true, Role: Role.Administrator };
    public bool NeedsAdministrator => options.Users == null && users.List().Count == 0;
    public User CurrentUser => current;
    internal bool PersistTelemetry => options.PersistTelemetry;
    public long IdentityVersion => Interlocked.Read(ref identityVersion);
    internal DateTimeOffset Now => options.Clock.GetUtcNow();

    /// <summary>所有服务复用时钟、存储与身份策略，避免界面生命周期产生多份后台任务。</summary>
    public ProductionSession(IProductionStore store, DeviceActions actions, ProductionOptions? options = null)
    {
        this.store = store;
        this.options = options ?? new();
        if (this.options.MaxSamples < 1 || this.options.Retention <= TimeSpan.Zero ||
            this.options.SampleInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
        users = this.options.Users ?? new AccountDirectory(store, this.options.Clock);
        Alarms = new(this, store, this.options.Clock);
        Recipes = new(this, store, actions);
        Records = new(this, store, this.options.ExportDirectory, faults);
    }

    /// <summary>本地查询保留原始质量及断点，按时间正序供绘图。</summary>
    public IReadOnlyList<Sample> History(string point, int count = 500)
    {
        Require(Role.Viewer);
        return store.Page<Sample>(Collection.SampleHistory, count, subject: point).Reverse().ToArray();
    }

    /// <summary>无效数据保留为 null。新采样到达时先评估告警，历史才使用独立的限速间隔。</summary>
    public void Update(IReadOnlyDictionary<string, decimal?> points, IReadOnlyDictionary<string, bool> connected)
        => Update(points, connected, null);

    /// <summary>完整快照可携带丢失通知的点名和原生状态，首次缺口不能被历史采样间隔吞掉。</summary>
    public void Update(IReadOnlyDictionary<string, decimal?> points, IReadOnlyDictionary<string, bool> connected,
        IReadOnlyDictionary<string, string>? notificationGaps)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (notificationGaps?.Keys.Any(key => points.GetValueOrDefault(key).HasValue) == true)
                points = points.ToDictionary(p => p.Key, p => notificationGaps.ContainsKey(p.Key) ? null : p.Value);
            Alarms.Evaluate(points, connected);
            // 实时模式仍按每帧质量评估告警，但不能定期清理已有历史。
            if (!PersistTelemetry) return;
            var stamp = options.Clock.GetTimestamp();
            var newlyLost = TrackGaps(notificationGaps);
            bool due = sampled == null || options.Clock.GetElapsedTime(sampled.Value, stamp) >= options.SampleInterval;
            if (!due && !newlyLost) return;
            if (due) sampled = stamp;
            try
            {
                if (due) SamplePoints(points);
                else CommitGaps(notificationGaps!.Keys.Where(points.ContainsKey));
            }
            catch (StorageException ex) { StorageFailed(ex); }
        }
    }

    /// <summary>同一站一次持续的缺口只记一条。存储异常时每站保留首次未落盘证据，限制缓存大小。</summary>
    private bool TrackGaps(IReadOnlyDictionary<string, string>? gaps)
    {
        if (gaps == null || gaps.Count == 0) { activeGaps.Clear(); return false; }
        HistoryGap = true;
        bool added = false;
        var byStation = gaps.GroupBy(pair => pair.Key.Split('.')[0]).ToArray();
        activeGaps.IntersectWith(byStation.Select(group => group.Key));
        foreach (var group in byStation)
        {
            if (!activeGaps.Add(group.Key)) continue;
            var first = group.First();
            var reason = $"{group.Key} 通知缺口 · {group.Count()} 个点 · {first.Key} · {first.Value}";
            pendingGaps.TryAdd(group.Key, Log("HistoryGap", reason, actor: "System"));
            added = true;
        }
        return added;
    }

    /// <summary>非采样时刻只补受影响数值点的断点，不提高其他设备的采样频率。</summary>
    private void CommitGaps(IEnumerable<string> points)
    {
        var now = Now;
        var affected = points.Where(key => pendingGaps.ContainsKey(key.Split('.')[0]));
        store.Commit([.. pendingGaps.Values, .. affected.Select(key => SampleChange(key, null, now))]);
        pendingGaps.Clear();
    }

    /// <summary>存储恢复后补入曲线断点，明确告知离线区间无法还原。</summary>
    private void SamplePoints(IReadOnlyDictionary<string, decimal?> points)
    {
        var now = Now;
        var rows = new List<Change>(pendingGaps.Values);
        if (!Healthy)
        {
            foreach (var key in points.Keys) rows.Add(SampleChange(key, null, now.AddTicks(-1)));
            rows.Add(Log("HistoryGap", StorageError!));
        }
        rows.AddRange(points.Select(p => SampleChange(p.Key, p.Value, now)));
        store.Commit(rows.ToArray());
        pendingGaps.Clear();
        if (++samples % 60 == 1) store.TrimHistory(now - options.Retention, options.MaxSamples);
        if (!Alarms.HasBacklog) StorageError = null;
    }

    /// <summary>以独立行持久化各点，允许分别查询不同时间范围。</summary>
    private static Change SampleChange(string point, decimal? value, DateTimeOffset now) =>
        new(Collection.SampleHistory, Guid.NewGuid().ToString("N"), new Sample(now, point, value), now, point);

    /// <summary>记录未经加工的错误供宿主日志系统接收，同时暴露界面降级状态。</summary>
    internal void StorageFailed(StorageException error)
    {
        StorageError = error.Message;
        HistoryGap = true;
        ReportError(error);
    }

    /// <summary>捕获后仍需留下正式诊断记录，避免存储损坏时递归写入操作日志。</summary>
    public void ReportError(Exception error)
    {
        if (options.OnError != null) options.OnError(error);
        else diagnostics.TraceEvent(System.Diagnostics.TraceEventType.Error, 0, error.ToString());
    }

    /// <summary>首次部署时由单一宿主初始化空的本地身份库，已有账户时拒绝重复初始化。</summary>
    public void InitializeAdministrator(string name, string password)
    {
        lock (identityGate)
        {
            if (options.Users != null || users.List().Count != 0)
                throw new ProductionException("仅允许在空的本地账户库中初始化管理员。");
            var admin = new User(name, Role.Administrator);
            ValidateUser(admin);
            Audit("AccountIntent", name);
            users.Save(admin, password);
            Audit("AccountSaved", name);
        }
    }

    /// <summary>身份验证失败不得保留上一个操作员的权限，迟到的验证不能覆盖已退出或已切换的身份。</summary>
    public bool Login(string name, string password)
    {
        long attempt;
        lock (identityGate)
        {
            current = Guest;
            attempt = Interlocked.Increment(ref identityVersion);
        }
        var account = users.Authenticate(name, password);
        lock (identityGate)
        {
            if (attempt != IdentityVersion) return false;
            var result = account is { Enabled: true } ? "Login" : "LoginDenied";
            store.Commit(Log(result, name, actor: name));
            if (account is not { Enabled: true }) return false;
            current = account;
            return true;
        }
    }

    /// <summary>先失效在途预览，再记录退出操作。</summary>
    public void Logout()
    {
        lock (identityGate)
        {
            var entry = Log("Logout", current.Name);
            current = Guest;
            Interlocked.Increment(ref identityVersion);
            store.Commit(entry);
        }
    }

    /// <summary>角色校验也在服务层执行，禁用账号无法绕过界面写入。</summary>
    internal void Require(Role minimum)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Healthy && minimum > Role.Viewer) throw new ProductionException("存储异常，已暂停写入。");
        var prior = current;
        if (prior.Enabled && users.Resolve(prior.Name) is { Enabled: true } authorized &&
            (prior == authorized ? ReferenceEquals(current, prior) :
                ReferenceEquals(Interlocked.CompareExchange(ref current, authorized, prior), prior)))
        {
            if (authorized.Role >= minimum) return;
        }
        throw new UnauthorizedAccessException("权限不足，请切换账户。");
    }

    /// <summary>向宿主提供写入前的授权复核。</summary>
    public void EnsureWrite() => Require(Role.Operator);

    /// <summary>登录切换和发送意图按同一把身份锁排序，降权时不得以缓存角色操作。</summary>
    public void RecordIntent(Guid id, string target, Role minimum, long version)
    {
        lock (identityGate)
        {
            if (version != IdentityVersion) throw new UnauthorizedAccessException("操作员已切换");
            Require(minimum < Role.Operator ? Role.Operator : minimum);
            CommandRecord(id, target, "发送意图");
        }
    }

    /// <summary>只有管理员能列出全部用户。</summary>
    public IReadOnlyList<User> ListUsers()
    {
        Require(Role.Administrator);
        return users.List();
    }

    /// <summary>初始化和后续账号维护使用相同的用户名约束。</summary>
    private static void ValidateUser(User user)
    {
        if (string.IsNullOrWhiteSpace(user.Name) || user.Name != user.Name.Trim() ||
            user.Name.Length > 48 || user.Name.Any(char.IsControl) || !Enum.IsDefined(user.Role))
            throw new ProductionException("无效的用户名或角色。");
    }

    /// <summary>禁止管理员误停用自己的账户，避免管理入口丢失。</summary>
    public void SaveUser(User user, string? password = null)
    {
        Require(Role.Administrator);
        ValidateUser(user);
        if (user.Name == current.Name && (!user.Enabled || user.Role != current.Role))
            throw new ProductionException("不能停用自己或变更自己的角色。");
        Audit("AccountIntent", user.Name);
        users.Save(user, password);
        Audit("AccountSaved", $"{user.Name} · {user.Role} · {user.Enabled}");
    }

    /// <summary>让宿主将外部点位动作纳入相同的审计记录。</summary>
    public void Audit(string action, string detail) => store.Commit(Log(action, detail));

    /// <summary>按目标建立索引，重启后恢复发送意图未闭合或结果未知的命令。</summary>
    public bool RequiresReview(string target)
    {
        var last = store.Page<OperationLog>(Collection.OperationLogs, 1, subject: "Command." + target).FirstOrDefault();
        return last?.Action is "发送意图" or "Unknown" or "释放待核对";
    }

    /// <summary>请求号、状态和目标共同存储。被拒绝的其他请求不能覆盖已有的未决请求。</summary>
    public void CommandRecord(Guid id, string target, string state)
    {
        var key = "Command." + target;
        var item = Log(state, $"{target} · {id:N}", id);
        if (state == "NotSent" && store.Page<OperationLog>(Collection.OperationLogs, 1, subject: key)
            .FirstOrDefault()?.Id != id) store.Commit(item);
        else store.Commit(item with { Subject = key });
    }

    /// <summary>关联操作号可由命令层统一传入。</summary>
    internal Change Log(string action, string detail, Guid? id = null, string? actor = null)
    {
        var entry = new OperationLog(id ?? Guid.NewGuid(), actor ?? current.Name, action, detail, Now);
        return new(Collection.OperationLogs, Guid.NewGuid().ToString("N"), entry, entry.Time, action);
    }

    /// <summary>添加项目故障字典。</summary>
    public void AddFault(Fault fault) => faults.Add(fault);

    /// <summary>生产服务拥有其存储句柄，退出时不再接受新样本。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            store.Dispose();
            diagnostics.Close();
        }
    }
}
