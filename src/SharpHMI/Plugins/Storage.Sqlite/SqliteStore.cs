using System.Text.Json;
using static Mugu.SharpHMI.Production.SqliteConnection;

namespace Mugu.SharpHMI.Production;

/// <summary>保留索引列与不可变 JSON 快照，避免历史定义变化后丢失设备与告警参数。</summary>
public sealed class SqliteStore : IProductionStore
{
    private readonly SqliteConnection database;
    private readonly object gate = new();
    private const int Version = 2;

    /// <summary>升级前保留原始文件，升级失败由事务回退。只支持本模块独占管理的数据库。</summary>
    public SqliteStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        database = new(path);
        try { Initialize(path); }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>已有文件禁止降级。迁移之前在回滚日志模式下获取写锁并生成只读副本。</summary>
    private void Initialize(string path)
    {
        database.Run("PRAGMA busy_timeout = 1000");
        var prior = database.Query("PRAGMA user_version", row => int.Parse(Column(row))).Single();
        if (prior == Version) return;
        if (prior > Version) throw new ProductionException("数据库由更高版本创建，不能降级。");
        Transaction(() =>
        {
            if (new FileInfo(path).Length > 0)
                File.Copy(path, $"{path}.v{prior}.{Guid.NewGuid():N}.bak");
            database.Run("CREATE TABLE IF NOT EXISTS SchemaVersions (version INTEGER PRIMARY KEY, changed INTEGER)");
            foreach (var table in Enum.GetValues<Collection>()) CreateTable(table);
            database.Run("INSERT OR IGNORE INTO SchemaVersions VALUES (?,?)", Version, DateTimeOffset.UtcNow.UtcTicks);
            database.Run($"PRAGMA user_version = {Version}");
        });
    }

    /// <summary>第二版增加按主题和时间过滤的索引，第一版中的原始 JSON 保持不变。</summary>
    private void CreateTable(Collection table)
    {
        database.Run($"CREATE TABLE IF NOT EXISTS {table} (id TEXT PRIMARY KEY, subject TEXT NOT NULL, " +
            "stamp INTEGER NOT NULL, revision INTEGER NOT NULL, data TEXT NOT NULL)");
        database.Run($"CREATE INDEX IF NOT EXISTS time_{table} ON {table} (stamp DESC)");
        database.Run($"CREATE INDEX IF NOT EXISTS key_{table} ON {table} (subject, stamp DESC)");
    }

    /// <summary>仅允许固定集合名，避免通过外部字符串构造查询。</summary>
    private static Collection Check(Collection table) =>
        Enum.IsDefined(table) ? table : throw new ArgumentOutOfRangeException(nameof(table));

    /// <summary>主键查不到时返回空，格式损坏则明确报告。</summary>
    public T? Find<T>(Collection table, string id)
    {
        lock (gate) return database.Query($"SELECT data FROM {Check(table)} WHERE id=?",
            row => Decode<T>(Column(row)), id).SingleOrDefault();
    }

    /// <summary>使用内部行号消除同一时刻多条操作的排序歧义。</summary>
    public IReadOnlyList<T> Page<T>(Collection table, int limit, int offset = 0,
        string? subject = null, DateTimeOffset? since = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var args = new List<object> { since?.UtcTicks ?? 0 };
        if (subject != null) args.Add(subject);
        args.Add(limit);
        args.Add(offset);
        var filter = subject == null ? "" : " AND subject=?";
        lock (gate) return database.Query($"SELECT data FROM {Check(table)} WHERE stamp>=?{filter} " +
            "ORDER BY stamp DESC,rowid DESC LIMIT ? OFFSET ?", row => Decode<T>(Column(row)), args.ToArray());
    }

    /// <summary>载荷不兼容时不能误认为没有历史记录。</summary>
    private static T Decode<T>(string payload)
    {
        try { return JsonSerializer.Deserialize<T>(payload) ?? throw new JsonException(); }
        catch (JsonException ex) { throw new StorageException("数据格式不兼容。", ex); }
    }

    /// <summary>限制浏览器每次最多返回一百行，永不展示账户表。</summary>
    public IReadOnlyList<DatabaseRow> Browse(Collection table, int limit, int offset)
    {
        if (table == Collection.Accounts) throw new UnauthorizedAccessException("不可浏览账户凭据。");
        lock (gate) return database.Query($"SELECT stamp,subject,id,data FROM {Check(table)} " +
            "ORDER BY stamp DESC,rowid DESC LIMIT ? OFFSET ?",
            row => new DatabaseRow(new(long.Parse(Column(row)), TimeSpan.Zero),
                Column(row, 1), Column(row, 2), Column(row, 3)), Math.Clamp(limit, 1, 100), Math.Max(offset, 0));
    }

    /// <summary>修改日志和业务记录采用同一短事务。</summary>
    public void Commit(params Change[] changes)
    {
        if (changes.Length == 0) return;
        lock (gate) Transaction(() =>
        {
            foreach (var item in changes) Save(item);
        });
    }

    /// <summary>在写锁内检查版本，再更新或插入，避免依赖特定版本的 UPSERT 扩展语法。</summary>
    private void Save(Change item)
    {
        var table = Check(item.Table);
        long revision = database.Query($"SELECT revision FROM {table} WHERE id=?",
            row => long.Parse(Column(row)), item.Id).SingleOrDefault();
        if (item.Expected.HasValue && item.Expected.Value != revision)
            throw new ProductionException("记录已更新，请刷新后重试。");
        database.Run($"INSERT OR REPLACE INTO {table} (id,subject,stamp,revision,data) VALUES (?,?,?,?,?)",
            item.Id, item.Subject, item.Time.UtcTicks, revision + 1, JsonSerializer.Serialize(item.Value));
    }

    /// <summary>在采样批次外定期清理过期及超额的历史样本。</summary>
    public void TrimHistory(DateTimeOffset before, int maxRows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRows);
        lock (gate) Transaction(() =>
        {
            database.Run("DELETE FROM SampleHistory WHERE stamp<?", before.UtcTicks);
            database.Run("DELETE FROM SampleHistory WHERE rowid IN " +
                "(SELECT rowid FROM SampleHistory ORDER BY stamp DESC,rowid DESC LIMIT -1 OFFSET ?)", maxRows);
        });
    }

    /// <summary>事务失败时保留回滚本身产生的错误。</summary>
    private void Transaction(Action work)
    {
        database.Run("BEGIN IMMEDIATE");
        try
        {
            work();
            database.Run("COMMIT");
        }
        catch (Exception original)
        {
            try { database.Run("ROLLBACK"); }
            catch (Exception rollback)
            {
                throw new StorageException("事务回退失败。", new AggregateException(original, rollback));
            }
            throw;
        }
    }

    /// <summary>等待当前事务结束后关闭。</summary>
    public void Dispose()
    {
        lock (gate) database.Dispose();
    }
}
