using Application.Core.Channel.Net.Packets;
using Application.Core.Channel.ServerData;

namespace Application.Core.Channel.Net.Handlers;

/// <summary>
/// 拍卖行窗口的「充值」按钮（C→S <c>MTS_CHARGE</c>，裸包）。
/// <para>
/// 客户端在 CITC 主窗口里把 1000 号按钮分发成 <c>0xFB</c>；服务端只需要回一条
/// <see cref="MTSPacketCreator.MTSChargeResult"/>，让客户端自行跳转到充值页面。
/// </para>
/// </summary>
public class MTSChargeHandler : ChannelHandlerBase
{
    readonly MTSManager _mtsManager;

    public MTSChargeHandler(MTSManager mtsManager)
    {
        _mtsManager = mtsManager;
    }

    public override Task HandlePacket(InPacket p, IChannelClient c)
    {
        if (!_mtsManager.IsOpened(c))
        {
            return Task.CompletedTask;
        }

        return c.SendPacket(MTSPacketCreator.MTSChargeResult());
    }
}
