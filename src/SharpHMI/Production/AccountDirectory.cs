using System.Security.Cryptography;

namespace Mugu.SharpHMI.Production;

/// <summary>仅本地身份插件持有凭据，外部操作记录永远不序列化账户详情。</summary>
internal sealed class AccountDirectory(IProductionStore store, TimeProvider clock) : IUserDirectory
{
    /// <summary>保留参数使旧密码可在升级后继续验证。</summary>
    private sealed record Account(User Profile, byte[] Salt, byte[] Hash, int Iterations);

    /// <summary>校验本地密码并拒绝停用账号。</summary>
    public User? Authenticate(string name, string password)
    {
        var account = store.Find<Account>(Collection.Accounts, name);
        if (account?.Profile.Enabled != true) return null;
        var expected = Derive(password, account.Salt, account.Iterations);
        return CryptographicOperations.FixedTimeEquals(account.Hash, expected) ? account.Profile : null;
    }

    /// <summary>写命令发出前重新获取角色。</summary>
    public User? Resolve(string name) => store.Find<Account>(Collection.Accounts, name)?.Profile;

    /// <summary>只向上层提供公开身份。</summary>
    public IReadOnlyList<User> List() => store.Page<Account>(Collection.Accounts, int.MaxValue)
        .Select(x => x.Profile).OrderBy(x => x.Name).ToArray();

    /// <summary>身份插件不存储明文，编辑角色时允许保留原密码。</summary>
    public void Save(User user, string? password)
    {
        var previous = store.Find<Account>(Collection.Accounts, user.Name);
        var account = string.IsNullOrEmpty(password)
            ? previous ?? throw new ProductionException("新账户需要密码。")
            : Create(user, password);
        store.Commit(new Change(Collection.Accounts, user.Name, account with { Profile = user }, clock.GetUtcNow()));
    }

    /// <summary>每次重设密码都生成新的随机盐。</summary>
    private static Account Create(User user, string password)
    {
        const int iterations = 600000;
        if (password.Length is < 4 or > 128) throw new ProductionException("密码长度须为 4 至 128 个字符。");
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        return new Account(user, salt, Derive(password, salt, iterations), iterations);
    }

    /// <summary>使用系统标准口令派生实现。</summary>
    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
}
