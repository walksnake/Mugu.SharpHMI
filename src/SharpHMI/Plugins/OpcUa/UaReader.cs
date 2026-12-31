using Opc.Ua;
using Opc.Ua.Client;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>按真实服务容量分批读取。只读请求可以在超限后缩小批次。</summary>
internal sealed class UaReader(ISession session, UaSettings settings, TimeProvider clock)
{
    private static readonly uint[] Metadata =
        [Attributes.NodeClass, Attributes.DataType, Attributes.ValueRank, Attributes.AccessLevel, Attributes.UserAccessLevel];
    private int _limit = Limit(settings.BatchSize, session.OperationLimits?.MaxNodesPerRead ?? 0);

    /// <summary>服务端限额为零时仍受本地请求上限约束。</summary>
    internal static int Limit(int local, uint server) => server == 0 ? local : (int)Math.Min(local, server);

    /// <summary>读取元数据可独立用于建站或提交前的原生权限复核。</summary>
    internal async Task<UaBinding[]> BindAsync(IEnumerable<UaPoint> points, CancellationToken token)
    {
        var bindings = points.Select(p => new UaBinding(p, p.Resolve(session.NamespaceUris))).ToArray();
        var request = bindings.Where(b => b.Node != null).SelectMany(b => Metadata.Select(attr =>
            new ReadValueId { NodeId = b.Node, AttributeId = attr })).ToArray();
        var values = await ReadAsync(request, token).ConfigureAwait(false);
        int offset = 0;
        for (int i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            if (binding.Node == null)
            {
                bindings[i] = binding with { Error = "未知命名空间 URI" };
                continue;
            }
            bindings[i] = CheckAttributes(binding, values, offset);
            offset += Metadata.Length;
        }
        return bindings;
    }

    /// <summary>检查节点类、精确内置类型与两层权限。不能让元数据故障污染邻点。</summary>
    private static UaBinding CheckAttributes(UaBinding binding, List<(DataValue Data, long At)> values, int offset)
    {
        var attrs = values.GetRange(offset, Metadata.Length).Select(item => item.Data).ToArray();
        var problem = attrs.FirstOrDefault(v => !StatusCode.IsGood(v.StatusCode));
        if (problem != null) return binding with { Error = $"0x{problem.StatusCode.Code:X8} 属性读取被拒绝" };
        if (attrs[0].Value is not ((int)NodeClass.Variable or NodeClass.Variable))
            return binding with { Error = "目标不是变量" };
        var expected = new NodeId((uint)binding.Point.NativeType);
        if (attrs[1].Value is not NodeId type || type != expected || attrs[2].Value is not ValueRanks.Scalar)
            return binding with { Error = "节点类型或维度不匹配" };
        if (attrs[3].Value is not byte access || attrs[4].Value is not byte user)
            return binding with { Error = "节点权限缺失" };
        return binding with { Access = (byte)(access & user) };
    }

    /// <summary>新读总是指定 maxAge=0，读取时刻绑定到每个实际批次。</summary>
    internal async Task<DriverSample[]> ValuesAsync(IEnumerable<UaBinding> points, CancellationToken token)
    {
        var bindings = points.Where(b => b.Point.Readable).ToArray();
        var request = bindings.Where(b => b.CanRead)
            .Select(b => new ReadValueId { NodeId = b.Node, AttributeId = Attributes.Value }).ToArray();
        var values = await ReadAsync(request, token).ConfigureAwait(false);
        var samples = new DriverSample[bindings.Length];
        int cursor = 0;
        for (int i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            if (!binding.CanRead) { samples[i] = binding.Unavailable; continue; }
            var (value, at) = values[cursor++];
            samples[i] = UaValues.Decode(binding.Point, value, at);
        }
        return samples;
    }

    /// <summary>同一取消令牌覆盖整个计划。单个请求也超限时直接失败。</summary>
    private async Task<List<(DataValue, long)>> ReadAsync(ReadValueId[] request, CancellationToken token)
    {
        var values = new List<(DataValue, long)>(request.Length);
        while (values.Count < request.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = FitMessage(request, values.Count);
            var slice = new ReadValueIdCollection(request.AsSpan(values.Count, count).ToArray());
            try
            {
                var reply = await session.ReadAsync(null, 0, TimestampsToReturn.Both, slice, token).ConfigureAwait(false);
                if (!StatusCode.IsGood(reply.ResponseHeader.ServiceResult))
                    throw new ServiceResultException(reply.ResponseHeader.ServiceResult);
                if (reply.Results.Count != count) throw new InvalidDataException("UA 批量读取响应项数不符");
                var at = clock.GetTimestamp();
                values.AddRange(reply.Results.Select(result => (result, at)));
            }
            catch (ServiceResultException ex) when (count > 1 && ex.StatusCode is StatusCodes.BadTooManyOperations
                or StatusCodes.BadResponseTooLarge or StatusCodes.BadRequestTooLarge or StatusCodes.BadEncodingLimitsExceeded)
            {
                _limit = count / 2;
            }
        }
        return values;
    }

    /// <summary>按协商消息上限限制标识符编码体积，并为请求头和安全字段预留空间。</summary>
    private int FitMessage(ReadValueId[] request, int offset)
    {
        int maximum = Math.Min(_limit, request.Length - offset);
        int bytes = session.EndpointConfiguration.MaxMessageSize;
        if (bytes <= 0) return maximum;
        using var encoder = new BinaryEncoder(session.MessageContext);
        for (int count = 0; count < maximum; count++)
        {
            request[offset + count].Encode(encoder);
            if (encoder.Position > bytes - Math.Min(2048, bytes / 4)) return Math.Max(1, count);
        }
        return maximum;
    }
}
