using Application.Core.Channel.Commands;
using Application.Resources.Messages;
using Application.Shared.Message;
using Google.Protobuf;

namespace Application.Core.Channel.Internal.Handlers
{
    /// <summary>
    /// 断开目标玩家的推送处理。
    /// <para>
    /// master 现在只把 <c>InvokeDisconnectPlayer</c> 推给**被断开者**，
    /// 操作者自己的成败由一元返回处理，所以这里不再需要关心 <c>res.Code</c> 的失败分支。
    /// </para>
    /// </summary>
    internal class InvokeDisconnectOneHandler : InternalSessionChannelHandler<ProtoService.DisconnectPlayerByNameResponse>
    {
        public InvokeDisconnectOneHandler(WorldChannelServer server) : base(server)
        {
        }

        public override int MessageId => (int)ChannelRecvCode.InvokeDisconnectPlayer;

        protected override Task HandleMessage(ProtoService.DisconnectPlayerByNameResponse res)
        {
            if (res.TargetId <= 0)
            {
                return Task.CompletedTask;
            }

            return _server.PushChannelCommandAsync(new InvokePlayerDisconnectCommand(res.TargetId));
        }

        protected override ProtoService.DisconnectPlayerByNameResponse Parse(ByteString data) => ProtoService.DisconnectPlayerByNameResponse.Parser.ParseFrom(data);
    }
}
