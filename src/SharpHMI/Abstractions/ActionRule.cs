using System.Text.Json.Serialization;

namespace Mugu.SharpHMI;

/// <summary>按操作用途保存约束，同一物理目标可有不同的入口和联动。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActionRule(string Scope, string Kind, string? Condition = null,
    decimal? Min = null, decimal? Max = null, decimal Factor = 1, decimal Divisor = 1, int[]? Choices = null)
{
    public bool Expected { get; init; } = true;
    public bool Hide { get; init; }

    /// <summary>受管动作始终使用完整站名，避免短名和跨站歧义。</summary>
    public string Name(string key) => $"{Scope}:{Kind}:{key}";
}

/// <summary>允许会话策略在实际发送之前复核账户及动作权限，避免仅凭显示名称授权。</summary>
public interface IActionPolicy : IWritePolicy
{
    long IdentityVersion { get; }
    /// <summary>完成角色复核和发送意图登记，任一步失败禁止发送。</summary>
    void RecordIntent(Guid id, string target, string action, long identity);
}
