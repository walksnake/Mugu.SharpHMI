using ToolGood.Words.Pinyin;

namespace Mugu.SharpHMI.Wpf;

/// <summary>全离线索引按拼音反查多音字，优先列出工控领域常用字及词组。</summary>
public sealed class PinyinCandidates : ICandidateProvider
{
    private const string Common = "的一是了我不人和在有他这为之来中上个国到说们大地子时道出而要于就下得可你年生自会那后能对着事其里所去行过家十用发天如然作方成者多日本好起都见经心前面也样此已从没动分还进以部定开制点入机理工表生产数值位水高低报警停罐阀电温度压流量监控设置液体料配输送正常";
    private const string Phrases = "你好 中国 中文 测试 示例 配方 配方名称 水罐 双罐 罐体 液位 上限 下限 温度 压力 流量 报警 告警 消音 确认 恢复 操作员 管理员 权限 启动 停止 运行 设备 生产 工单 批次 产品 监控 数据 输入 输出 阀门 电机 进料 出料 自动 手动 正常 异常 断线 连接 通信 故障 历史 记录 清洗 清水 标准 备用 车间 一线 二线 名称 参数 保存 添加 修改 新建 传感器 加热 搅拌 高温 低温 水泵";
    private static readonly Lazy<Dictionary<string, List<string>>> Index = new(Build);

    /// <summary>使用宿主配置的输入词组之前可先查完整拼音或单字。</summary>
    public IReadOnlyList<string> Lookup(string spelling) =>
        Index.Value.TryGetValue(spelling, out var values) ? values : [];

    /// <summary>首次启用中文时才建索引，英文和数字项目无需加载字库。</summary>
    private static Dictionary<string, List<string>> Build()
    {
        Dictionary<string, List<string>> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var word in Phrases.Split(' ')) Add(result, WordsHelper.GetPinyin(word), word);
        foreach (var c in Common.Concat(Enumerable.Range(0x4E00, 0x9FA6 - 0x4E00).Select(i => (char)i)).Distinct())
            foreach (var key in WordsHelper.GetAllPinyin(c)) Add(result, key, c.ToString());
        return result;
    }

    /// <summary>多音字无声调索引中去重，保持优先顺序。</summary>
    private static void Add(Dictionary<string, List<string>> index, string key, string value)
    {
        key = key.Replace('Ü', 'V').Replace('ü', 'v');
        if (!index.TryGetValue(key, out var values)) index[key] = values = [];
        if (!values.Contains(value)) values.Add(value);
    }
}
