using System.Buffers.Binary;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Mitsubishi;

/// <summary>以独占的连续 22 个 D 字与 PLC 协作，仅 PLC 在自身逻辑中改变目标位。</summary>
internal sealed class McWordBitWriter(int start) : IWordBitWriter
{
    private const int Words = 22;
    private Guid? _pending;
    public string ReservedTarget => $"D:{start * 16L}:{Words * 16}";

    /// <summary>不推测设备能力、寄存器位置或现场已部署的 PLC 协作逻辑。</summary>
    internal static McWordBitWriter? Create(ProtocolOptions options, bool extended)
    {
        var mode = options.Get("WordBitWrite", "Disabled");
        if (mode == "Disabled" && options.Get("WordBitBase", "") == "") return null;
        if (mode != "PlcHandshake")
            throw new ArgumentException("字内位写仅支持显式 PlcHandshake 和专用 WordBitBase。");
        if (options.Number("MaxWords", 960, 1, 960) < 12)
            throw new ArgumentException("字内位请求需要至少 12 个字的连续传输能力。");
        var max = extended ? int.MaxValue : 0xffffff;
        return new(options.Number("WordBitBase", -1, 0, max - Words + 1));
    }

    /// <summary>包含跨界的多字点和只读别名都不能占用本设备专用区。</summary>
    internal void Check(NativePoint point)
    {
        var address = point.Address;
        if (address.Area == "D" && address.Start < start + (long)Words && address.Start + point.Width > start)
            throw new ArgumentException($"{point.Id} 与字内位握手区重叠。");
    }

    /// <summary>先核实空闲，写满请求后最后发布。设备应答丢失时禁止覆盖或重试。</summary>
    public async Task<DriverWrite> WriteAsync(INativeWire wire, NativeAddress address, bool value, Guid id, CancellationToken token)
    {
        try
        {
            var state = await StatusAsync(wire, token).ConfigureAwait(false);
            if (state.Busy || state.Id == id)
                return new(DriverWriteState.NotSent, "位写握手未空闲或请求号已使用。");
            if (_pending.HasValue && (_pending != state.Id || state.Code is not (1 or 2)))
                return new(DriverWriteState.NotSent, "上次位写应答尚未核实，禁止覆盖握手区。");
            var staged = await wire.ExchangeAsync(Area(0, 12), Encode(address, value, id), token).ConfigureAwait(false);
            if (staged.Code != 0) return new(DriverWriteState.NotSent, "请求暂存失败。", staged.Status);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) { throw new PreparationException(ex); }
        _pending = id;
        var sent = await wire.ExchangeAsync(Area(12, 1), [1, 0], token).ConfigureAwait(false);
        if (sent.Rejected) _pending = null;
        if (sent.Code != 0) return new(sent.Rejected ? DriverWriteState.Rejected : DriverWriteState.Unknown,
            "提交标志未获确认。", sent.Status);
        return await ConfirmAsync(wire, id, token).ConfigureAwait(false);
    }

    /// <summary>按 .NET Guid 字节顺序传输请求号，字地址固定为低字在前的无符号 32 位。</summary>
    private static byte[] Encode(NativeAddress address, bool value, Guid id)
    {
        byte[] buffer = new byte[24];
        id.TryWriteBytes(buffer);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), checked((uint)address.Start));
        buffer[20] = checked((byte)address.Mask!.Value);
        buffer[22] = value ? (byte)1 : (byte)0;
        return buffer;
    }

    /// <summary>等待只读取应答区，沿用本次超时，不重发请求也不重复获取站锁。</summary>
    private async Task<DriverWrite> ConfirmAsync(INativeWire wire, Guid id, CancellationToken token)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var state = await StatusAsync(wire, token).ConfigureAwait(false);
            if (!state.Busy)
            {
                if (state.Id != id) return new(DriverWriteState.Unknown, "PLC 应答与请求号不一致。");
                if (state.Code is 1 or 2) _pending = null;
                return state.Code switch
                {
                    1 => new(DriverWriteState.Acknowledged, "PLC 已处理位写请求。"),
                    2 => new(DriverWriteState.Rejected, "PLC 拒绝位写请求。"),
                    _ => new(DriverWriteState.Unknown, $"未识别的位写结果 {state.Code}。")
                };
            }
            await Task.Delay(10, token).ConfigureAwait(false);
        }
        return new(DriverWriteState.Unknown, "PLC 尚未确认位写请求。");
    }

    /// <summary>PLC 先写入请求号和结果，再清零发布标志。状态区一次读取。</summary>
    private async Task<(bool Busy, Guid Id, ushort Code)> StatusAsync(INativeWire wire, CancellationToken token)
    {
        var reply = await wire.ExchangeAsync(Area(12, 10), null, token).ConfigureAwait(false);
        if (reply.Code != 0) throw new IOException($"读取握手应答失败 {reply.Status}。");
        return (BinaryPrimitives.ReadUInt16LittleEndian(reply.Data) != 0, new Guid(reply.Data.AsSpan(2, 16)),
            BinaryPrimitives.ReadUInt16LittleEndian(reply.Data.AsSpan(18)));
    }

    /// <summary>只允许使用专用 D 区的字帧，业务地址不参与报文寻址。</summary>
    private Block Area(int offset, int count) => new(0xa8, false, start + (long)offset, count, []);
}
