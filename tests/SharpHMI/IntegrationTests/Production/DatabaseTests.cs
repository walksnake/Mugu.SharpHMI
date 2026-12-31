using System.Buffers.Binary;
using System.IO;
using Mugu.SharpHMI.Production;
using static Fixtures;

/// <summary>覆盖生产存储、权限和记录服务的真实 SQLite 文件。</summary>
internal static class DatabaseTests
{
    /// <summary>复用同一个物理 SQLite 文件模拟中途退出和不同请求号的冲突。</summary>
    public static void CommandRecord_Restart_PreservesUnknownUntilReviewed()
    {
        var path = FilePath();
        const string target = "PLC_B.HighLimit";
        var id = Guid.NewGuid();
        using (var s = Session(path)) s.CommandRecord(id, target, "发送意图");
        using (var s = Session(path))
        {
            Check(s.RequiresReview(target));
            s.CommandRecord(id, target, "Unknown");
            s.CommandRecord(Guid.NewGuid(), target, "NotSent");
        }
        using (var s = Session(path))
        {
            Check(s.RequiresReview(target));
            s.CommandRecord(Guid.NewGuid(), target, "已人工核对当前值");
            s.CommandRecord(Guid.NewGuid(), "PLC_A.Jog", "释放待核对");
        }
        using var restored = Session(path);
        Check(!restored.RequiresReview(target));
        Check(restored.RequiresReview("PLC_A.Jog"));
    }

    /// <summary>第二行失败时第一行也必须回退，并正确处理多字节键。</summary>
    public static void Commit_ConflictingEdits_RollsBack()
    {
        using var db = new SqliteStore(FilePath());
        var key = "中文' ; DROP TABLE Accounts -- ";
        var row = new Change(Collection.OperationLogs, key, "值", DateTimeOffset.UtcNow, Expected: 0);
        db.Commit(row);
        Reject<ProductionException>(() => db.Commit(row with { Id = "other" }, row));
        Check(db.Find<string>(row.Table, key) == "值" && db.Find<string>(row.Table, "other") == null);
        Reject<UnauthorizedAccessException>(() => db.Browse(Collection.Accounts, 20, 0));
    }

    /// <summary>SQLite 文件头中的 user_version 用于构造保留原业务记录的旧库和新版库。</summary>
    public static void Open_OldAndNewerSchemas_BackupOrReject()
    {
        var file = FilePath();
        using (var store = new SqliteStore(file))
            store.Commit(new Change(Collection.OperationLogs, "old", "旧数据", DateTimeOffset.UtcNow));
        SetVersion(file, 1);
        using (var store = new SqliteStore(file)) Check(store.Find<string>(Collection.OperationLogs, "old") == "旧数据");
        Check(Directory.EnumerateFiles(Root, Path.GetFileName(file) + ".v1.*.bak").Count() == 1);
        SetVersion(file, 3);
        Reject<ProductionException>(() => new SqliteStore(file));
        Check(BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(file).AsSpan(60)) == 3);
    }

    /// <summary>只修改独立测试文件的版本字段。</summary>
    private static void SetVersion(string path, int version)
    {
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(60), version);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>非演示项目无需硬编码身份即可首次部署，已有账户不能重置。</summary>
    public static void InitializeAdministrator_EmptyDirectory_OnlyOnce()
    {
        var file = FilePath();
        using (var initial = new ProductionSession(new SqliteStore(file), new Plant().Actions))
        {
            initial.InitializeAdministrator("manager", "local-test-pass");
            Check(!initial.IsAdmin);
        }
        using var session = new ProductionSession(new SqliteStore(file), new Plant().Actions);
        Reject<ProductionException>(() => session.InitializeAdministrator("other", "local-test-pass"));
        Check(session.Login("manager", "local-test-pass") && session.ListUsers().Count == 1);
    }

    /// <summary>真实密码提供者、只读目录、采样摘要和未授权查询。</summary>
    public static void Query_UsersAndRecords_RespectsPermissions()
    {
        using var session = new ProductionSession(new SqliteStore(FilePath()), new Plant().Actions,
            new() { ExportDirectory = Root, SampleInterval = TimeSpan.Zero });
        session.ConfigureTankDemo();
        Check(session.Login("admin", "123456"));
        session.SaveUser(new("test", Role.Engineer), "甲乙1234");
        Check(session.ListUsers().Count == 4);
        session.SaveUser(new("test", Role.Viewer));
        Check(!session.Login("admin", "nope") && !session.CanWrite);
        Check(session.Login("test", "甲乙1234"));
        Reject<UnauthorizedAccessException>(() => session.ListUsers());
        Reject<UnauthorizedAccessException>(() => session.Records.Browse(Collection.SampleHistory, 1));
        Reject<UnauthorizedAccessException>(() => session.Records.Files(1));
        Check(session.Login("admin", "123456"));
        session.Update(new Dictionary<string, decimal?> { ["A"] = 10 }, new Dictionary<string, bool>());
        session.Update(new Dictionary<string, decimal?> { ["A"] = null }, new Dictionary<string, bool>());
        var report = session.Records.Summary(DateTimeOffset.MinValue).Single();
        Check(report.Gaps == 1 && report.Count == 1 && report.Mean == 10);
        var name = session.Records.Export(DateTimeOffset.MinValue);
        Check(session.Records.ReadFile(name).Count == 2);
        Reject<ProductionException>(() => session.Records.ReadFile("../test"));
        Check(session.Records.Faults("E02").Count == 1 && session.Records.Operations(1).Count == 1);
        Check(session.History("A").Count == 2 && session.Records.Browse(Collection.SampleHistory, 1, 1).Count == 1);
    }

    /// <summary>实时告警继续工作，审计依赖不可用时禁止写入，恢复后补入缺口。</summary>
    public static void Update_StorageFailure_ReportsGap()
    {
        var stub = new StoreStub(new SqliteStore(FilePath()));
        using var session = Session(store: stub);
        session.Alarms.Register(new("A", "A", "A", "A"));
        var values = new Dictionary<string, decimal?> { ["A"] = 1 };
        var links = new Dictionary<string, bool> { ["A"] = true };
        stub.Fail = true;
        session.Update(values, links);
        Check(session.HistoryGap && !session.CanWrite && session.Alarms.Open().Count == 1);
        Reject<ProductionException>(session.EnsureWrite);
        stub.Fail = false;
        session.Update(values, links);
        Check(session.CanWrite && session.History("A").First().Value == null);
    }
}
