using Opc.Ua;
using Opc.Ua.Server;

namespace Mugu.SharpHMI.TestFixtures.OpcUa;

/// <summary>独立点表以 UA 原生 CLR 类型建立变量，故障注入和正常写入分别计数。</summary>
internal sealed class PlantNodes : CustomNodeManager2
{
    private readonly Dictionary<string, BaseDataVariableState> _nodes = [];
    private int _writes;
    internal int Writes => Volatile.Read(ref _writes);
    internal ushort Index => NamespaceIndex;

    /// <summary>URI 由模拟站定义，重启后可能分配到不同索引。</summary>
    internal PlantNodes(IServerInternal server, ApplicationConfiguration config) :
        base(server, config, UaStation.PlantUri) { }

    /// <summary>包含数字和字符串 NodeId、多种标量及只读节点。</summary>
    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        lock (Lock)
        {
            Add("Level", (ushort)485, DataTypeIds.UInt16);
            Add("Limit", (ushort)800, DataTypeIds.UInt16);
            Add("Numeric", (ushort)0x1234, DataTypeIds.UInt16, 1001u);
            Add("Count", -2, DataTypeIds.Int32);
            Add("Running", true, DataTypeIds.Boolean);
            Add("Float", 1.0f, DataTypeIds.Float);
            Add("Name", "液", DataTypeIds.String);
            Add("Byte", (byte)254, DataTypeIds.Byte);
            Add("ReadOnly", (ushort)9, DataTypeIds.UInt16, writable: false);
        }
    }

    /// <summary>按地址直接访问 Variable，声明 ValueRank 与权限供真实客户端预检。</summary>
    private void Add(string name, object value, NodeId type, uint? numeric = null, bool writable = true)
    {
        var access = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead;
        var node = new BaseDataVariableState(null)
        {
            NodeId = numeric.HasValue ? new NodeId(numeric.Value, NamespaceIndex) : new NodeId(name, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex), DisplayName = name, SymbolicName = name,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType, ReferenceTypeId = ReferenceTypeIds.Organizes,
            ValueRank = ValueRanks.Scalar, DataType = type, Value = value, StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow, AccessLevel = access, UserAccessLevel = access,
            MinimumSamplingInterval = 10, Historizing = false, OnSimpleWriteValue = OnWrite
        };
        _nodes.Add(name, node);
        AddPredefinedNode(SystemContext, node);
    }

    /// <summary>写入计数来自服务器调用，业务示例直接改变模拟液位不计入请求。</summary>
    private ServiceResult OnWrite(ISystemContext context, NodeState node, ref object value)
    {
        Interlocked.Increment(ref _writes);
        return ServiceResult.Good;
    }

    /// <summary>读取模拟设备实际值，与客户端缓存无关。</summary>
    internal object Value(string name)
    {
        lock (Lock) return _nodes[name].Value;
    }

    /// <summary>更新状态及时间戳后通知真正的订阅队列。</summary>
    internal void Update(string name, object value, uint status = StatusCodes.Good, NodeId? dataType = null)
    {
        lock (Lock)
        {
            var variable = _nodes[name];
            if (dataType != null) variable.DataType = dataType;
            variable.Value = value;
            variable.Timestamp = DateTime.UtcNow;
            variable.StatusCode = status;
            variable.ClearChangeMasks(SystemContext, false);
        }
    }
}
