using Mugu.SharpHMI;
using Mugu.SharpHMI.S7;
using Mugu.SharpHMI.TestFixtures.S7;
using S7.Net;
using InvalidDataException = System.IO.InvalidDataException;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
await Connect_SdkClient_IndependentRead(deadline.Token);
await ReadWrite_EndianAndCancellation_ExactWire(deadline.Token);
await Read_Segments_RejectRestrictedDb(deadline.Token);
await Read_Snap7MissingDb_IsolatesOnlyExactResponse(deadline.Token);
await Write_WrongOrLostReply_Unknown(deadline.Token);
Parse_InvalidPoint_FailsBeforeConnecting();

/// <summary>使用独立 SDK 证明模拟端可被另一客户端读出。</summary>
static async Task Connect_SdkClient_IndependentRead(CancellationToken token)
{
    await using var station = new S7Station { Level=720 };
    using var plc = new Plc(CpuType.S71500,"127.0.0.1",station.Port,0,1);
    await plc.OpenAsync(token);
    var bytes = await plc.ReadBytesAsync(DataType.DataBlock,1,2,2,token);
    Check(Convert.ToHexString(bytes)=="02D0");
}

/// <summary>用非零负值和浮点字节验证大端和单笔提交，取消不得上网。</summary>
static async Task ReadWrite_EndianAndCancellation_ExactWire(CancellationToken token)
{
    await using var station=new S7Station { Pdu=480 };
    Convert.FromHexString("1234FFFE3F80000011223344").CopyTo(station.Db,2);
    var device=Settings(station.Port,"S71500");
    device.Tags[1].Type="Int16";
    device.Tags.Add(new(){Id="Float",Address="DB1.DBD6",Type="Float32",Access="ReadWrite"});
    device.Tags.Add(new(){Id="DWord",Address="DB1.DBD10",Type="UInt32"});
    await using var driver=(IDetailedPointDriver)new S7Provider().Create(device);
    var values=await driver.ReadAsync(token);
    Check(values["Level"] is (ushort)0x1234 && values["Limit"] is (short)-2);
    Check(values["Float"] is 1.0f && values["DWord"] is 0x11223344U);
    var tag=device.Tags[4];
    Check((await driver.WriteOnceAsync(tag,2.5f,driver.Epoch,Guid.NewGuid(),new(true))).State==DriverWriteState.NotSent);
    Check((await driver.WriteOnceAsync(tag,2.5f,driver.Epoch,Guid.NewGuid(),token)).State==DriverWriteState.Acknowledged);
    Check(station.WriteCount==1 && Convert.ToHexString(station.Db,6,4)=="40200000");
    var both=await Task.WhenAll(driver.ReadAsync(token),driver.ReadAsync(token));
    Check(both.All(x=>x["Float"] is 2.5f));
}

/// <summary>不同机型只核对选择器、原始字节与回环行为。</summary>
static async Task Read_Segments_RejectRestrictedDb(CancellationToken token)
{
    foreach (string cpu in new[]{"S7300","S7400","S71200","S71500"})
    {
        await using var station = new S7Station { Level=720, Limit=855, SplitResponse=true, Pdu=64 };
        station.Memory[0]=0x82;
        var device=Settings(station.Port,cpu);
        device.Tags.Add(new() {Id="Text", Address="DB1.DBB6", Type="String", Encoding="ASCII",
            Options={new(){Key="Capacity",Value="42"}} });
        station.Db[6]=42;
        station.Db[7]=1;
        station.Db[8]=65;
        await using var driver=(IDetailedPointDriver)new S7Provider().Create(device);
        var data=await driver.AcquireAsync(ReadIntent.Baseline,null,token);
        Check(data.Samples.Single(s=>s.Id=="Text").Value is "A");
        Check(data.Samples.Single(s=>s.Id=="Level").Value is (ushort)720);
        Check(data.Samples.Single(s=>s.Id=="Blocked").Quality==PointQuality.Bad);
        Check(station.Requests.Any(r=>Convert.ToHexString(r).EndsWith("0401120A10020004000184000010")));
        Check((await driver.WriteOnceAsync(device.Tags[2],true,driver.Epoch,Guid.NewGuid(),token)).State==DriverWriteState.Acknowledged);
        Check(station.Memory[0]==0x8a);
        Check((await driver.WriteOnceAsync(device.Tags[3],(ushort)0,driver.Epoch,Guid.NewGuid(),token)).State==DriverWriteState.Rejected);
        station.Db[7]=255;
        Check((await driver.AcquireAsync(ReadIntent.Verify,"Text",token)).Samples.Single().Quality==PointQuality.Bad);
    }
}

/// <summary>实测 Snap7 的缺失区响应只影响该项，伪造长度或额外负载仍须断开。</summary>
static async Task Read_Snap7MissingDb_IsolatesOnlyExactResponse(CancellationToken token)
{
    foreach (string hex in new[] { "0A000004", "05000004", "0A000003", "0A040004", "0A00000400", "07000004" })
    {
        bool valid = hex is "0A000004" or "05000004";
        await using var station = new S7Station { Level = 720, ReadError = Convert.FromHexString(hex) };
        await using var driver = (IDetailedPointDriver)new S7Provider().Create(Settings(station.Port,"S71500"));
        try
        {
            var batch = await driver.AcquireAsync(ReadIntent.Baseline,null,token);
            Check(valid);
            Check(batch.Samples.Single(p => p.Id == "Blocked").Quality == PointQuality.Bad);
            Check(batch.Samples.Single(p => p.Id == "Level").Value is (ushort)720);
        }
        catch (IOException ex) when (!valid && ex.Message == "S7 错误项长度不符")
        {
            continue;
        }
    }
}

/// <summary>只有正确引用号才允许确认，过期代禁止重发。</summary>
static async Task Write_WrongOrLostReply_Unknown(CancellationToken token)
{
    await using var station = new S7Station { MismatchWrite=true };
    var device=Settings(station.Port,"S71500");
    device.Options.Clear();
    device.Options.Add(new(){Key="LocalTsap",Value="256"});
    device.Options.Add(new(){Key="RemoteTsap",Value="257"});
    await using var driver=(IDetailedPointDriver)new S7Provider().Create(device);
    for(int i=0;i<2;i++)
    {
        var epoch=(await driver.AcquireAsync(ReadIntent.Baseline,null,token)).Epoch;
        Check((await driver.WriteOnceAsync(device.Tags[1],(ushort)855,epoch,Guid.NewGuid(),token)).State==DriverWriteState.Unknown);
        Check((await driver.WriteOnceAsync(device.Tags[1],(ushort)995,epoch,Guid.NewGuid(),token)).State==DriverWriteState.NotSent);
        Check(station.Limit==855 && station.WriteCount==i+1);
        station.DropNextWriteResponse=true;
    }
}

/// <summary>类型不匹配、非绝对地址、越界和不开放的写区均应失败。</summary>
static void Parse_InvalidPoint_FailsBeforeConnecting()
{
    foreach(string address in new[]{"DB0.DBW0","DB1.DBW65535","M1.9","QW10","IW0","DB1.DBD1","Symbol"})
    {
        var device=Settings(102,"S71500");
        device.Tags[1].Address=address;
        try { new S7Provider().Create(device); }
        catch(ArgumentException) { continue; }
        throw new InvalidDataException(address);
    }
}

/// <summary>相邻字并读，另一 DB 独立返回拒绝。</summary>
static Device Settings(int port,string cpu) => new()
{
    Driver="S7Classic", Host="127.0.0.1", Port=port, AllowWrites=true,
    Options={ new(){Key="Cpu",Value=cpu},new(){Key="Rack",Value="0"},new(){Key="Slot",Value="1"} },
    Tags={ new(){Id="Level",Address="DB1.DBW2"},new(){Id="Limit",Address="DB1.DBW4",Access="ReadWrite"},
        new(){Id="Bit",Address="M0.3",Type="Bool",Access="ReadWrite"},new(){Id="Blocked",Address="DB2.DBW0",Access="ReadWrite"} }
};

/// <summary>保留失败位置。</summary>
static void Check(bool ok,[System.Runtime.CompilerServices.CallerLineNumber]int line=0)
{
    if(!ok) throw new InvalidDataException($"S7 断言失败 第 {line} 行");
}
