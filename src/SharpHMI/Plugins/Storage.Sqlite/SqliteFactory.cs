namespace Mugu.SharpHMI.Production;

/// <summary>默认相对于宿主目录存储，便于在离线触摸屏上备份。</summary>
public sealed class SqliteFactory : IStoreFactory
{
    public string FileName { get; set; } = "data/hmi.db";

    /// <summary>保留可配置的持久化位置，避免依赖当前工作目录。</summary>
    public IProductionStore Open() => new SqliteStore(Path.GetFullPath(FileName, AppContext.BaseDirectory));
}
