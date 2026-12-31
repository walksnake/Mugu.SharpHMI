using Microsoft.Extensions.DependencyInjection;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Operations;

/// <summary>用独立内存站复现同名身份、条件和释放时序变化。</summary>
internal static partial class Program
{
    /// <summary>不用任何设备专有代码即可构建受管站。</summary>
    private static HmiSettings Managed()
    {
        var catalog = new PointCatalog();
        catalog.Add([
            new("A.Gate", "X", "Bool"),
            new("A.Speed", "D", "UInt16", true, Actions: [new("Run", "Edit", "A.Gate", Min: 1, Max: 30, Factor: 100)]),
            new("A.Mode", "W", "UInt16", true, Actions: [new("Run", "Select", Choices: [1, 3])]),
            new("A.Start", "Y", "Bool", true, Actions: [new("Run", "Jog", "A.Gate"), new("Service", "Jog")])
        ]);
        var station = new Device { Id = "A", Driver = "Memory", PollIntervalMs = 20, AllowWrites = true };
        var settings = new HmiSettings { Devices = { station } };
        catalog.Install(station, settings.Actions);
        return settings;
    }

    /// <summary>权限与输入在直接调用路径上仍然生效。</summary>
    private static async Task Rules_ManagedActions_RejectBypassAndStaleInput()
    {
        var user = new ActionUser();
        await using var app = new Composition(Plugins, s =>
        {
            s.AddSingleton<IWritePolicy>(user);
            s.AddSingleton<IMemoryFeedback>(user);
        });
        var malformed = Managed();
        malformed.Actions[0].Rule = malformed.Actions[0].Rule! with { Factor = 0 };
        Throws(() => app.Create(malformed));
        await using var engine = app.Create(Managed());
        engine.Start();
        await Until(() => engine.Snapshot["A.Gate"].ValidValue is true);
        Check(!engine.CanRequest("Set", "A.Start") && engine.ActionId("A.Start", "Jog") == null);
        var id = engine.ActionId("A.Speed", "Edit")!;
        Throws(() => engine.Preview(id, 31));
        Throws(() => engine.Preview(id, 1.234m));
        Throws(() => engine.Preview(engine.ActionId("A.Mode", "Select")!, 2));
        var pending = engine.Preview(id, 12.34m);
        user.IdentityVersion++;
        Check((await engine.SubmitAsync(pending, true)).State == WriteState.NotSent);
        await Jog_GateChanged_ReleasesOnce(engine, user, id);
        var valid = engine.Preview(id, 12.34m);
        Check(Equals(valid.Value, (ushort)1234) && (await engine.SubmitAsync(valid, true)).State == WriteState.Readback);
        await Jog_IdentityExpired_RequiresReview(engine, user);
    }

    /// <summary>已置位后即使启动联动失效，也只能配对复位原目标。</summary>
    private static async Task Jog_GateChanged_ReleasesOnce(HmiEngine engine, ActionUser user, string id)
    {
        var pending = engine.Preview(id, 5);
        var press = engine.Preview(engine.ActionId("A.Start", "Jog", "Run")!);
        Check((await engine.SubmitWhileHeldAsync(press, default)).State == WriteState.Readback);
        Check(!engine.CanRequest(engine.ActionId("A.Start", "Jog", "Service")!));
        user.Gate = false;
        await Until(() => engine.Snapshot["A.Gate"].ValidValue is false);
        Check(!engine.CanRequest(id));
        Check((await engine.ReleaseAsync(press)).State == WriteState.Readback);
        Throws(() => engine.ReleaseAsync(press).GetAwaiter().GetResult());
        user.Gate = true;
        await Until(() => engine.CanRequest(id));
        Check((await engine.SubmitAsync(pending, true)).State == WriteState.NotSent);
    }

    /// <summary>会话切换后不可代替新用户发送复位，目标仍为真时不得解除待核对状态。</summary>
    private static async Task Jog_IdentityExpired_RequiresReview(HmiEngine engine, ActionUser user)
    {
        var press = engine.Preview(engine.ActionId("A.Start", "Jog", "Run")!);
        Check((await engine.SubmitWhileHeldAsync(press, default)).State == WriteState.Readback);
        user.IdentityVersion++;
        var result = await engine.ReleaseAsync(press);
        Check(result.State == WriteState.NotSent && engine.RequiresReview(press.Target));
        var current = engine.Snapshot[press.Target];
        Check(current.ValidValue is true && !engine.Reconcile(press.Target, current.Version));
    }

    /// <summary>用身份版本和可切换输入模拟真实用户会话。</summary>
    private sealed class ActionUser : IActionPolicy, IMemoryFeedback
    {
        internal volatile bool Gate = true;
        public long IdentityVersion { get; set; }
        public string Operator => "User";
        /// <summary>只给本站提供只读模拟输入。</summary>
        public IReadOnlyDictionary<string, object> Read(string station) => new Dictionary<string, object> { ["Gate"] = Gate };
        /// <summary>由目标清单限制可写范围。</summary>
        public bool Authorize(string target, string action) => target.StartsWith("A.");
        /// <summary>发送时必须仍为同一登录会话。</summary>
        public void RecordIntent(Guid id, string target, string action, long identity) => Check(identity == IdentityVersion);
        /// <summary>断言回执能关联请求。</summary>
        public void Record(Guid id, string target, string status) => Check(id != Guid.Empty);
    }
}
