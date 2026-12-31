using System.Runtime.InteropServices;
using static Mugu.SharpHMI.Production.NativeDatabase;

namespace Mugu.SharpHMI.Production;

/// <summary>单个存储实例持有一个连接。调用方负责串行化事务边界。</summary>
internal sealed class SqliteConnection : IDisposable
{
    private nint handle;

    /// <summary>打开失败时同样释放 SQLite 返回的部分连接。</summary>
    public SqliteConnection(string path)
    {
        var code = sqlite3_open(path, out handle);
        if (code == 0) return;
        try { Check(code); }
        finally { Dispose(); }
    }

    /// <summary>单行 JSON 载荷与内部整数列统一转为 UTF-8 字符串处理。</summary>
    public static string Column(nint stmt, int column = 0) =>
        Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, column)) ?? "";

    /// <summary>限定执行一条参数化命令，DDL 与 PRAGMA 也走同一条路径。</summary>
    public int Run(string sql, params object[] args)
    {
        Query(sql, statement => true, args);
        return sqlite3_changes(handle);
    }

    /// <summary>语句提前失败时释放其已绑定的临时副本。</summary>
    public List<T> Query<T>(string sql, Func<nint, T> read, params object[] args)
    {
        ObjectDisposedException.ThrowIf(handle == 0, this);
        Check(sqlite3_prepare_v2(handle, sql, -1, out var statement, 0));
        try
        {
            for (int i = 0; i < args.Length; i++)
                Bind(statement, i + 1, args[i]);
            var rows = new List<T>();
            int code;
            while ((code = sqlite3_step(statement)) == 100)
                rows.Add(read(statement));
            if (code != 101) Check(code);
            return rows;
        }
        finally { sqlite3_finalize(statement); }
    }

    /// <summary>显式拒绝 NUL 避免按 C 风格结束符截断主键和搜索条件。</summary>
    private void Bind(nint statement, int index, object arg)
    {
        if (arg is not string value)
        {
            Check(sqlite3_bind_int64(statement, index, Convert.ToInt64(arg)));
            return;
        }
        if (value.Contains('\0')) throw new ArgumentException("数据库参数包含非法字符。");
        Check(sqlite3_bind_text(statement, index, value, -1, -1));
    }

    /// <summary>保留原生错误码，便于区分存储失败与无匹配业务行。</summary>
    private void Check(int code)
    {
        if (code == 0) return;
        var reason = Marshal.PtrToStringUTF8(sqlite3_errmsg(handle));
        throw new StorageException($"SQLite ({code}) {reason}", new IOException(reason));
    }

    /// <summary>幂等关闭，避免重复释放本机资源。</summary>
    public void Dispose()
    {
        if (handle == 0) return;
        Check(sqlite3_close_v2(handle));
        handle = 0;
    }
}
