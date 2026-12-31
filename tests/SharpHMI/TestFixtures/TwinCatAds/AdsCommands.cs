using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TestFixtures.TwinCatAds;

/// <summary>独立实现 ADS 读、写和 ReadWrite 服务，句柄只在对应客户端和符号版本内有效。</summary>
internal sealed class AdsCommands(AdsStation station)
{
    private readonly Dictionary<uint, (byte Version, string Name)> _handles = [];
    private uint _next = 0x1234;

    /// <summary>处理按句柄访问和按名称查询两组命令。</summary>
    public byte[]? Reply(ushort command, ReadOnlySpan<byte> body)
    {
        if (body.Length < 12) return ReadReply(0x705);
        uint group = ReadUInt32LittleEndian(body);
        uint offset = ReadUInt32LittleEndian(body[4..]);
        int length = ReadInt32LittleEndian(body[8..]);
        return command switch
        {
            2 when group == 0xF008 => ReadReply(0, [station.IgnoreLayoutVersion ? (byte)1 : station.Version]),
            2 when group == 0xF005 => Read(offset, length),
            3 when length == body.Length - 12 => Write(group, offset, body[12..]),
            9 when body.Length >= 16 && ReadInt32LittleEndian(body[12..]) == body.Length - 16 =>
                Exchange(group, offset, length, body[16..]),
            _ => ReadReply(0x701)
        };
    }

    /// <summary>旧句柄不能解析到下载后的新变量。</summary>
    public string? Path(uint handle) =>
        _handles.TryGetValue(handle, out var entry) && entry.Version == station.Version ? entry.Name : null;

    /// <summary>显式回读单独计数，确保没有用通知中的数值冒充回读。</summary>
    private byte[] Read(uint offset, int length)
    {
        station.Count(0xF005);
        var name = Path(offset);
        if (name == null) return ReadReply(0x711);
        if (station.RejectRead == name) return ReadReply(0x704);
        var value = station.Variable(name)!.Data;
        return value.Length == length ? ReadReply(0, value) : ReadReply(0x705);
    }

    /// <summary>只接受 F006 释放句柄和 F005 写入，在拒绝权限时不改变值。</summary>
    private byte[]? Write(uint group, uint offset, ReadOnlySpan<byte> bytes)
    {
        if (group == 0xF006 && bytes.Length == 4)
        {
            station.Count(group);
            return Code(_handles.Remove(ReadUInt32LittleEndian(bytes)) ? 0u : 0x711u);
        }
        if (group != 0xF005) return Code(0x702);
        var name = Path(offset);
        if (name == null) return Code(0x711);
        var field = station.Variable(name)!;
        if (field.ReadOnly || station.RejectWrites) return Code(0x704);
        if (bytes.Length != field.Data.Length) return Code(0x705);
        return station.Write(name, bytes.ToArray()) ? null : Code(0);
    }

    /// <summary>F003 的名称以零结束，句柄由服务端动态分配。</summary>
    private byte[] Exchange(uint group, uint offset, int length, ReadOnlySpan<byte> data)
    {
        if (group == 0xF080) return Sum(offset, length, data);
        if (data.Length < 2 || data[^1] != 0) return ReadReply(0x706);
        var name = Encoding.UTF8.GetString(data[..^1]);
        if (station.Variable(name) is not { } symbol) return ReadReply(0x710);
        if (group == 0xF009) return Info(name, symbol, length);
        if (group != 0xF003 || length != 4) return ReadReply(0x705);
        var handle = _next++;
        _handles[handle] = (station.Version, name);
        return ReadReply(0, Code(handle));
    }

    /// <summary>普通批读成功与否都保留每项预先声明的槽位。</summary>
    private byte[] Sum(uint count, int length, ReadOnlySpan<byte> data)
    {
        station.Count(0xF080);
        if (station.SumError != 0) return ReadReply(station.SumError);
        if (count is 0 or > 500 || data.Length != 12 * count || length < count * 4 || length > 65535)
            return ReadReply(0x705);
        var result = new byte[length];
        int cursor = (int)count * 4;
        for (int i = 0; i < count; i++)
        {
            var item = data[(i * 12)..];
            if (ReadUInt32LittleEndian(item) != 0xF005) return ReadReply(0x702);
            var name = Path(ReadUInt32LittleEndian(item[4..]));
            int size = ReadInt32LittleEndian(item[8..]);
            if (size < 1 || size > length - cursor) return ReadReply(0x705);
            var code = CopyValue(name, result.AsSpan(cursor, size));
            WriteUInt32LittleEndian(result.AsSpan(i * 4), code);
            cursor += size;
        }
        return cursor == length ? ReadReply(0, result) : ReadReply(0x705);
    }

    /// <summary>异常只写入本项的状态，不向失败槽位泄漏旧值。</summary>
    private uint CopyValue(string? path, Span<byte> destination)
    {
        if (path == null) return 0x711;
        var value = station.Variable(path)!;
        if (station.RejectRead == path) return 0x704;
        if (destination.Length != value.Data.Length) return 0x705;
        value.Data.CopyTo(destination);
        return 0;
    }

    /// <summary>符号记录使用独立编码，符号名、类型名与空注释各有终止字节。</summary>
    private static byte[] Info(string path, PlcVariable variable, int capacity)
    {
        var name = Encoding.UTF8.GetBytes(path);
        var type = Encoding.ASCII.GetBytes(variable.TypeName);
        var record = new byte[33 + name.Length + type.Length];
        if (record.Length > capacity) return ReadReply(0x705);
        WriteInt32LittleEndian(record, record.Length);
        WriteUInt32LittleEndian(record.AsSpan(4), 0x4020);
        WriteInt32LittleEndian(record.AsSpan(12), variable.Data.Length);
        WriteUInt32LittleEndian(record.AsSpan(16), variable.TypeCode);
        WriteUInt32LittleEndian(record.AsSpan(20), variable.ReadOnly ? 0x20u : 0u);
        WriteUInt16LittleEndian(record.AsSpan(24), (ushort)name.Length);
        WriteUInt16LittleEndian(record.AsSpan(26), (ushort)type.Length);
        name.CopyTo(record, 30);
        type.CopyTo(record, 31 + name.Length);
        return ReadReply(0, record);
    }

    /// <summary>读响应先给出设备状态码和有效字节数。</summary>
    private static byte[] ReadReply(uint code, byte[]? data = null)
    {
        var bytes = new byte[8 + (data?.Length ?? 0)];
        WriteUInt32LittleEndian(bytes, code);
        WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        data?.CopyTo(bytes, 8);
        return bytes;
    }

    /// <summary>写入应答、句柄均为四字节小端序。</summary>
    private static byte[] Code(uint code)
    {
        var bytes = new byte[4];
        WriteUInt32LittleEndian(bytes, code);
        return bytes;
    }
}
