using Opc.Ua;
using Opc.Ua.Server;

namespace Mugu.SharpHMI.TestFixtures.OpcUa;

/// <summary>使用官方安全通道和会话实现，不引用客户端编解码器。</summary>
internal sealed class StationServer(int padding) : StandardServer
{
    internal PlantNodes Nodes { get; private set; } = null!;

    /// <summary>在目标命名空间前加入无关 URI，模拟同一项目重新部署后索引变化。</summary>
    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        for (int i = 0; i < padding; i++) server.NamespaceUris.GetIndexOrAppend("urn:padding:" + i);
        Nodes = new PlantNodes(server, configuration);
        return new MasterNodeManager(server, configuration, null, new INodeManager[] { Nodes });
    }

    /// <summary>提供匿名和具名测试令牌，两类身份都先校验对端证书。</summary>
    protected override void OnServerStarted(IServerInternal server)
    {
        base.OnServerStarted(server);
        server.SessionManager.ImpersonateUser += Authenticate;
    }

    /// <summary>只有测试站本身使用该固定凭据，无效身份直接拒绝激活会话。</summary>
    private static void Authenticate(Opc.Ua.Server.ISession session, ImpersonateEventArgs args)
    {
        if (args.NewIdentity is AnonymousIdentityToken) return;
        if (args.NewIdentity is UserNameIdentityToken user && user.UserName == "operator" &&
            user.DecryptedPassword.AsSpan().SequenceEqual("fixture-only"u8))
        {
            args.Identity = new UserIdentity(user);
            return;
        }
        args.IdentityValidationError = new ServiceResult(StatusCodes.BadUserAccessDenied);
    }
}
