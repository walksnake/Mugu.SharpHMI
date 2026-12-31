using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Mugu.SharpHMI.TestFixtures.MelsecFins;

/// <summary>独立回环 FINS 内存区站，字访问和位访问共用同一批内存字。</summary>
public sealed class FinsSlave : FixtureStation, IAsyncDisposable, IDisposable
{
    private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly Task _receive;
    private int _disposed;
    public StationTable<ushort> Cio { get; } = new();
    public StationTable<ushort> Work { get; } = new();
    public StationTable<ushort> Hold { get; } = new();
    public StationTable<ushort> Aux { get; } = new();

    /// <summary>默认由系统选择回环端口，便于测试并行。</summary>
    public FinsSlave()
    {
        Port = ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;
        _receive = ServeAsync(Stop.Token);
    }

    /// <summary>只回复标准内存区命令，离线时保持端口但不响应。</summary>
    private async Task ServeAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var packet = await _socket.ReceiveAsync(token).ConfigureAwait(false);
                if (!Online || packet.Buffer.Length < 18) continue;
                await ProcessAsync(packet.Buffer, packet.RemoteEndPoint, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            Log.TraceEvent(TraceEventType.Verbose, 1, ex.Message);
        }
    }

    /// <summary>模拟交换源与目标路由，发送故障帧不会污染下一站数据。</summary>
    private async Task ProcessAsync(byte[] request, IPEndPoint endpoint, CancellationToken token)
    {
        if (request[0] != 0x80 || request[1] != 0 || request[10] != 1 || request[11] is not (1 or 2)) return;
        var fault = Capture(request, request[11] == 2);
        byte[] result = fault switch
        {
            FixtureFault.Reject => [0x11, 0x03],
            FixtureFault.Uncertain => [0x00, 0x40],
            _ => Execute(request)
        };
        if (fault == FixtureFault.Drop) return;
        byte[] response = [0xc0, 0, request[2], .. request[6..9], .. request[3..6], .. request[9..12], .. result];
        if (fault == FixtureFault.WrongRoute) response[7]++;
        if (fault == FixtureFault.WrongCommand) response[11]++;
        if (fault == FixtureFault.Reserved) response[1]++;
        if (fault == FixtureFault.WrongSequence) response[9]++;
        if (fault == FixtureFault.BadLength) response = [.. response, 0];
        if (fault == FixtureFault.BadData) response[^1] = 3;
        if (fault == FixtureFault.StaleThenGood && LastResponse.Length > 0)
            await _socket.SendAsync(LastResponse, endpoint, token).ConfigureAwait(false);
        LastResponse = response;
        await DeliverAsync(response, endpoint, fault, token).ConfigureAwait(false);
    }

    /// <summary>错端点和重复报文用于检查客户端来源校验与去重。</summary>
    private async Task DeliverAsync(byte[] data, IPEndPoint endpoint, FixtureFault fault, CancellationToken token)
    {
        if (fault == FixtureFault.WrongOrigin)
        {
            using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await other.SendAsync(data, endpoint, token).ConfigureAwait(false);
            return;
        }
        await _socket.SendAsync(data, endpoint, token).ConfigureAwait(false);
        if (fault == FixtureFault.Duplicate) await _socket.SendAsync(data, endpoint, token).ConfigureAwait(false);
    }

    /// <summary>独立校验区域、宽度和多字节数量。</summary>
    private byte[] Execute(byte[] request)
    {
        bool bits = request[12] < 128;
        int area = request[12] & 127;
        var table = area switch { 2 => Words, 48 => Cio, 49 => Work, 50 => Hold, 51 => Aux, _ => null };
        if (table == null) return [0x11, 0x01];
        bool write = request[11] == 2;
        if (write && table == Aux) return [0x21, 1];
        int count = request[16] * 256 + request[17];
        int width = bits ? count : 2 * count;
        int start = request[13] * 256 + request[14];
        if (count is < 1 or > 990 || request[15] > (bits ? 15 : 0) || request.Length != 18 + (write ? width : 0))
            return [0x10, 2];
        byte[] result = new byte[write ? 2 : 2 + width];
        for (int i = 0; i < count; i++)
        {
            if (bits) AccessBit(table, start, i, request, result);
            else if (write) table[start + i] = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(18 + i * 2));
            else BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2 + i * 2), table[start + i]);
        }
        return result;
    }

    /// <summary>位地址按 16 位字连续增长，逐位更新而不改变其他位。</summary>
    private static void AccessBit(StationTable<ushort> table, int start, int index, byte[] request, byte[] result)
    {
        int offset = request[15] + index;
        int word = start + offset / 16;
        int mask = 1 << (offset % 16);
        if (request[11] == 1) result[2 + index] = (byte)((table[word] & mask) == 0 ? 0 : 1);
        else table[word] = (ushort)(request[18 + index] == 1 ? table[word] | mask : table[word] & ~mask);
    }

    /// <summary>支持同步关闭。</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>先取消挂起的接收操作，再释放资源。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await Stop.CancelAsync().ConfigureAwait(false);
        _socket.Dispose();
        await _receive.ConfigureAwait(false);
        Stop.Dispose();
        Log.Close();
    }
}
