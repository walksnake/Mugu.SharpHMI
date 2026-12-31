using System.IO;
using System.Windows;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using static Fixtures;

/// <summary>只执行生产模块定向场景，使用临时数据库、虚拟时钟和独立 WPF 线程。</summary>
internal static class Program
{
    /// <summary>失败即退出非零状态，成功时给出覆盖的业务范围。</summary>
    [STAThread]
    private static void Main()
    {
        try
        {
            DatabaseTests.Commit_ConflictingEdits_RollsBack();
            Intent_ReloginAndMissingSamples_BlocksStaleRequest();
            DatabaseTests.Open_OldAndNewerSchemas_BackupOrReject();
            DatabaseTests.Query_UsersAndRecords_RespectsPermissions();
            DatabaseTests.InitializeAdministrator_EmptyDirectory_OnlyOnce();
            DatabaseTests.CommandRecord_Restart_PreservesUnknownUntilReviewed();
            DatabaseTests.Update_StorageFailure_ReportsGap();
            NotificationTests.Update_GapBetweenSamples_KeepsAlarmUnknown();
            NotificationTests.Update_SimultaneousLoss_RecordsOneEventPerStation();
            NotificationTests.Update_StorageUnavailable_RetainsPendingGap();
            AlarmTests.Evaluate_RuleTransitions_PreservesEventIdentity();
            AlarmTests.Update_RebootAndDisconnect_RetainsOpenEvents();
            AlarmTests.Update_LiveOnly_PreservesAuditAndExistingData();
            RecipeTests.Publish_RestoreAndConflicts_CreatesNewVersion();
            RecipeTests.ApplyAsync_PartialAndReconnect_DoesNotReplay();
            RecipeTests.AcceptDifference_ChangedDuringReview_RequiresFreshEvidence();
            RecipeTests.ApplyAsync_AtomicContract_RequiresProof();
            RecipeTests.ApplyAsync_InterruptAfterIntent_HoldsRequest();
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ViewTests.Show_ProductionControls_TouchAndLanguage();
            application.Shutdown();
            Console.WriteLine("生产管理验证通过 · SQLite 迁移与回滚、身份审计、告警状态、配方与分站执行、断线恢复、数据查询、WPF 页面");
        }
        finally { Clean(); }
    }

    /// <summary>名字相同也必须使旧票据失效，缺失的实时告警不能当作正常。</summary>
    private static void Intent_ReloginAndMissingSamples_BlocksStaleRequest()
    {
        using var session = Session(persistTelemetry: false);
        var version = session.IdentityVersion;
        session.Logout();
        Check(session.Login("admin", "ok"));
        Reject<UnauthorizedAccessException>(() => session.RecordIntent(Guid.NewGuid(), "A.Speed", Role.Engineer, version));
        var state = new SessionState();
        state.Start(session, [new LimitAlarm { Point = "A.Error" }]);
        var values = new Dictionary<string, Mugu.SharpHMI.Sample> { ["A.Error"] = new(false, "") { HasGap = true } };
        state.Refresh(values);
        Check(state.Missing == 1 && state.Summary(false).Contains("采样不完整"));
        values["A.Error"] = new(false, "");
        state.Refresh(values);
        Check(state.Missing == 0 && state.User?.Name == "admin");
    }
}

/// <summary>每组使用独立的测试库，所有运行文件保留在当前项目的编译输出目录。</summary>
internal static class Fixtures
{
    /// <summary>在测试夹具注册双罐业务对象，产品库不含任何演示口令。</summary>
    public static void ConfigureTankDemo(this ProductionSession session)
    {
        if (session.NeedsAdministrator)
        {
            session.InitializeAdministrator("admin", "123456");
            Check(session.Login("admin", "123456"));
            session.SaveUser(new("operator", Role.Operator), "1234");
            session.SaveUser(new("viewer", Role.Viewer), "1111");
        }
        session.Alarms.Register(new("TankBHigh", "PLC_B", "Calc.BPercent", "TankBHigh",
            "Calc.BHighPercent", OnDelayMs: 2000, OffDelayMs: 1000) { Group = "Tanks", Deadband = 2 });
        foreach (var station in new[] { "PLC_A", "PLC_B" })
            session.Alarms.Register(new(station + "Link", station, "", "Link", OnDelayMs: 1000)
                { Connection = true, Severity = "Warning", Group = "Tanks" });
        var field = new RecipeField("BHigh", "B 罐上限", "%", "ApplyHighLimit", 1, 100, 1, "Tank B limit");
        session.Recipes.Register(new("TankLimits", 1, [field]));
        session.AddFault(new("E01", "液位超限", "核对进水与有效上限。"));
        session.AddFault(new("E02", "通信中断", "核对站号、端口和连接。"));
    }

    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "checks-" + Guid.NewGuid().ToString("N"));

    /// <summary>每个用例使用具有唯一名称的数据库。</summary>
    public static string FilePath() => Path.Combine(Root, Guid.NewGuid().ToString("N") + ".db");

    /// <summary>清理测试夹具创建的文件，不枚举删除外部路径。</summary>
    public static void Clean()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var path in Directory.EnumerateFiles(Root)) File.Delete(path);
        Directory.Delete(Root);
    }

    /// <summary>使用测试替身隔离与密码校验无关的流程。</summary>
    public static ProductionSession Session(string? path = null, DeviceActions? actions = null,
        TestClock? clock = null, IProductionStore? store = null, TimeSpan? sampleInterval = null,
        bool persistTelemetry = true)
    {
        var session = new ProductionSession(store ?? new SqliteStore(path ?? FilePath()),
            actions ?? new Plant().Actions, new()
            {
                ExportDirectory = Root, Clock = clock ?? new TestClock(), PersistTelemetry = persistTelemetry,
                Users = new Users(), SampleInterval = sampleInterval ?? TimeSpan.Zero
            });
        session.ConfigureTankDemo();
        Check(session.Login("admin", "ok"));
        return session;
    }

    /// <summary>失败保留断言表达式，提高定位效率。</summary>
    public static void Check(bool result, [System.Runtime.CompilerServices.CallerArgumentExpression("result")] string? expr = null)
    {
        if (!result) throw new InvalidOperationException("断言失败 · " + expr);
    }

    /// <summary>告警、权限、持久化均精确核对异常类型。</summary>
    public static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"预期抛出 {typeof(T).Name}");
    }

    /// <summary>模拟宿主身份适配器。</summary>
    private sealed class Users : IUserDirectory
    {
        /// <summary>不同用户名绑定不同测试角色。</summary>
        public User? Authenticate(string name, string password) => password == "ok" ? Resolve(name) : null;

        /// <summary>模拟会话权限来源。</summary>
        public User? Resolve(string name) => new(name, name == "admin" ? Role.Administrator : Role.Viewer);

        /// <summary>返回不含凭据的公开账户。</summary>
        public IReadOnlyList<User> List() => [Resolve("admin")!, Resolve("viewer")!];

        /// <summary>只读目录拒绝修改。</summary>
        public void Save(User user, string? password) => throw new NotSupportedException();
    }
}

/// <summary>以毫秒推进，边界检查无需等待系统时间。</summary>
internal sealed class TestClock : TimeProvider
{
    private readonly DateTimeOffset start = DateTimeOffset.UtcNow;
    public long Tick { get; set; }
    public override long TimestampFrequency => 1000;
    /// <summary>秒表与时区无关。</summary>
    public override long GetTimestamp() => Tick;
    /// <summary>时间戳与采样源同步。</summary>
    public override DateTimeOffset GetUtcNow() => start.AddMilliseconds(Tick);
}

/// <summary>记录目标和发送次数的独立设备替身。</summary>
internal sealed class Plant
{
    public int Writes { get; private set; }
    public decimal Limit { get; set; } = 800;
    public bool FailB { get; set; }
    public DeviceActions Actions => new(Preview, Write);

    /// <summary>采用相同工程换算，断线后可以手动改变设备实际值。</summary>
    private TargetPreview Preview(string action, decimal input) =>
        action == "A" ? new("PLC_A.Speed", 0, input, 1) : new("PLC_B.HighLimit", Limit, input * 10, 1);

    /// <summary>模拟已生效的 A 站和可能超时的 B 站。</summary>
    private Task<ApplyResult> Write(string action, decimal value, TargetPreview target, Guid id, CancellationToken token)
    {
        Writes++;
        if (action == "A") return Task.FromResult(new ApplyResult(ApplyStatus.Effective, "A"));
        if (FailB) throw new TimeoutException();
        Limit = target.Encoded;
        return Task.FromResult(new ApplyResult(ApplyStatus.Readback, "B"));
    }
}
