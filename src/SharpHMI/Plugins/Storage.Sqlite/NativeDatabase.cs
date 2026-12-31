using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Mugu.SharpHMI.Production;

/// <summary>使用 Windows 自带的 SQLite 接口，确保只在 Windows 系统目录解析本机组件。</summary>
internal static class NativeDatabase
{
    private const string Library = "winsqlite3.dll";

    /// <summary>以 UTF-8 文件名打开已有库或创建新库。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out nint db);

    /// <summary>只在所有语句已释放后关闭句柄。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_close_v2(nint db);

    /// <summary>在连接上保留失败原因。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint sqlite3_errmsg(nint db);

    /// <summary>只接受内部固定的 SQL 模板。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string text,
        int length, out nint statement, nint tail);

    /// <summary>要求 SQLite 复制 UTF-8 参数以便调用后安全移动托管字符串。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_bind_text(nint statement, int index,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int length, nint destroy);

    /// <summary>整数独立绑定以使用日期与版本索引。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_bind_int64(nint statement, int index, long value);

    /// <summary>每次推进一行，用返回码区分结束与失败。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_step(nint statement);

    /// <summary>在下一次推进前读取完整数据。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint sqlite3_column_text(nint statement, int index);

    /// <summary>校验乐观更新是否命中。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_changes(nint db);

    /// <summary>无论语句执行是否成功，都释放其本机内存。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sqlite3_finalize(nint statement);
}
