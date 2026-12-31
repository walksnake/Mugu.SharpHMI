using System.Collections.Concurrent;
using System.Globalization;

namespace Mugu.SharpHMI.Operations;

/// <summary>仅显式选择模拟驱动时生效，每个设备独立保存数据。</summary>
public sealed class MemoryProvider : IDriverProvider
{
    private readonly IMemoryFeedback? _feedback;

    /// <summary>无扩展的宿主保留原模拟行为。</summary>
    public MemoryProvider() { }

    /// <summary>模拟反馈只注入内存驱动，其他协议无法取得该入口。</summary>
    public MemoryProvider(IMemoryFeedback feedback) => _feedback = feedback;

    /// <summary>不在连接异常时自动替换真实驱动。</summary>
    public bool Supports(string driver) => driver == "Memory";
    /// <summary>按指定点表生成可重复的离线模拟站。</summary>
    public IPointDriver Create(Device device) => new Station(device, _feedback);

    /// <summary>点位读写故意不依赖协议地址和 Modbus 类型。</summary>
    private sealed class Station(Device device, IMemoryFeedback? feedback) : IPointDriver
    {
        private readonly ConcurrentDictionary<string, object> _data =
            new(device.Tags.ToDictionary(t => t.Id, t => Initial(t)));

        /// <summary>按不随显示语言变化的格式解析模拟初值。</summary>
        private static object Initial(Tag tag) => tag.Type switch
        {
            "Bool" => tag.Initial == "1" || bool.TryParse(tag.Initial, out var b) && b,
            "String" => tag.Initial,
            _ => decimal.Parse(tag.Initial, CultureInfo.InvariantCulture)
        };

        /// <summary>只返回点表声明可读的部分。</summary>
        public Task<IReadOnlyDictionary<string, object>> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var points = device.Tags.Where(t => t.Access != "WriteOnly").ToDictionary(t => t.Id, t => _data[t.Id]);
            if (feedback != null)
            {
                foreach (var (id, value) in feedback.Read(device.Id))
                {
                    if (!device.Tags.Any(t => t.Id == id && t.Access == "ReadOnly") ||
                        !points.TryGetValue(id, out var prior) || prior.GetType() != value.GetType())
                        throw new InvalidDataException($"模拟反馈越界或类型不符 {device.Id}.{id}");
                    points[id] = value;
                }
            }
            return Task.FromResult<IReadOnlyDictionary<string, object>>(points);
        }

        /// <summary>保持模拟与实站相同的写入约束。</summary>
        public Task WriteAsync(Tag tag, object value, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!device.AllowWrites || !device.Tags.Contains(tag) || tag.Access == "ReadOnly")
                throw new DriverRejectedException("模拟点位只读");
            _data[tag.Id] = value;
            return Task.CompletedTask;
        }

        /// <summary>模拟驱动无外部句柄。</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>仅提供本站只读模拟量，不接触驱动内部数据和实际命令回读。</summary>
public interface IMemoryFeedback
{
    /// <summary>每次采样使用与写入回执隔离的状态快照。</summary>
    IReadOnlyDictionary<string, object> Read(string station);
}
