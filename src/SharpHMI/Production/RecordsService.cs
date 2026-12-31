using System.Globalization;
using System.Text;

namespace Mugu.SharpHMI.Production;

/// <summary>时段内有效样本和缺口分别统计，缺测不计为零值。</summary>
public sealed record Report(string Point, int Count, int Gaps, decimal? Minimum, decimal? Maximum, decimal? Mean);

/// <summary>文件浏览器仅展示受控目录中的已导出报表。</summary>
public sealed record ReportFile(string Name, long Bytes, DateTimeOffset Time);

/// <summary>按权限提供历史查询、报表和只读检查，不暴露数据库连接与外部路径。</summary>
public sealed class RecordsService
{
    private readonly ProductionSession session;
    private readonly IProductionStore store;
    private readonly string? directory;
    private readonly IReadOnlyList<Fault> faults;

    /// <summary>报表目录只能由宿主配置。</summary>
    internal RecordsService(ProductionSession session, IProductionStore store, string? path, IReadOnlyList<Fault> faults)
    {
        this.session = session;
        this.store = store;
        directory = path == null ? null : Path.GetFullPath(path);
        this.faults = faults;
    }

    /// <summary>查找故障码或中文、英文说明。</summary>
    public IReadOnlyList<Fault> Faults(string query = "", int limit = 25, int offset = 0)
    {
        session.Require(Role.Viewer);
        return faults.Where(f => $"{f.Code} {f.Message} {f.EnglishMessage}".Contains(query,
            StringComparison.OrdinalIgnoreCase)).Skip(offset).Take(limit).ToArray();
    }

    /// <summary>原始采样支持单点和全站分页。</summary>
    public IReadOnlyList<Sample> Samples(int limit, int offset = 0, string? point = null)
    {
        session.Require(Role.Viewer);
        return store.Page<Sample>(Collection.SampleHistory, limit, offset, point);
    }

    /// <summary>操作员可核对动作审计。</summary>
    public IReadOnlyList<OperationLog> Operations(int limit, int offset = 0)
    {
        session.Require(Role.Operator);
        return store.Page<OperationLog>(Collection.OperationLogs, limit, offset);
    }

    /// <summary>工程师才可以查看底层记录，身份集合始终拒绝。</summary>
    public IReadOnlyList<DatabaseRow> Browse(Collection table, int limit, int offset = 0)
    {
        session.Require(Role.Engineer);
        if (table == Collection.Accounts) throw new UnauthorizedAccessException("禁止读取凭据。");
        return store.Browse(table, limit, offset);
    }

    /// <summary>以时间区间约束统计，平均值只基于实际采样。</summary>
    public IReadOnlyList<Report> Summary(DateTimeOffset since)
    {
        session.Require(Role.Operator);
        return store.Page<Sample>(Collection.SampleHistory, int.MaxValue, since: since)
            .GroupBy(x => x.Point).OrderBy(x => x.Key).Select(Summarize).ToArray();
    }

    /// <summary>汇总时保留无有效样本的点位。</summary>
    private static Report Summarize(IGrouping<string, Sample> group)
    {
        var data = group.Select(x => x.Value).ToArray();
        int missing = data.Count(x => x == null);
        var mean = data.Average();
        return new(group.Key, data.Length - missing, missing, data.Min(), data.Max(),
            mean.HasValue ? decimal.Round(mean.Value, 3) : null);
    }

    /// <summary>在受控目录新建 UTF-8 报表文件，避免覆盖既有操作证据。</summary>
    public string Export(DateTimeOffset since)
    {
        var data = Summary(since);
        var name = $"report-{session.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv";
        var path = Path.Combine(DirectoryRoot(), name);
        session.Audit("ExportIntent", name);
        using (var writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(true)))
        {
            writer.NewLine = "\n";
            writer.WriteLine("开始时间,点位,有效样本,缺口,最小值,最大值,平均值");
            foreach (var row in data)
                writer.WriteLine(FormattableString.Invariant($"{since:O},{Quote(row.Point)},{row.Count},{row.Gaps},{row.Minimum},{row.Maximum},{row.Mean}"));
        }
        session.Audit("Export", name);
        return name;
    }

    /// <summary>防止点名被电子表格当作公式。</summary>
    private static string Quote(string value)
    {
        if (value.Length > 0 && "=+-@\t\r\n ".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>只列出应用导出的普通报表，跳过重解析点。</summary>
    public IReadOnlyList<ReportFile> Files(int limit, int offset = 0)
    {
        session.Require(Role.Operator);
        return new DirectoryInfo(DirectoryRoot()).EnumerateFiles("report-*.csv")
            .Where(x => !x.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(x => x.LastWriteTimeUtc).Skip(offset).Take(limit)
            .Select(x => new ReportFile(x.Name, x.Length, x.LastWriteTimeUtc)).ToArray();
    }

    /// <summary>外部名称只允许匹配当前目录中文件，不接受路径或链接。</summary>
    public IReadOnlyList<string> ReadFile(string name, int limit = 25, int offset = 0)
    {
        session.Require(Role.Operator);
        if (!Files(int.MaxValue).Any(x => x.Name == name)) throw new ProductionException("报表已移除。");
        return File.ReadLines(Path.Combine(DirectoryRoot(), name)).Skip(offset).Take(limit).ToArray();
    }

    /// <summary>宿主未授权目录时关闭文件功能。</summary>
    private string DirectoryRoot()
    {
        if (directory == null) throw new ProductionException("未指定报表目录。");
        return Directory.CreateDirectory(directory).FullName;
    }
}
