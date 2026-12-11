using Application.Core.Channel;
using Application.Core.Client;
using Application.Core.Game.Players;
using Application.Core.Game.Trades;
using Application.Shared.MapObjects.Players;
using Application.Shared.Models;
using Application.Shared.Net;
using Application.Shared.Servers;
using DotNetty.Transport.Channels;
using scripting.npc;

namespace Application.Plugin.FakeCharacter
{
    internal class FakeClient : IChannelClient
    {
        public FakeClient(WorldChannel worldChannel) { CurrentServer = worldChannel; }
        public WorldChannel CurrentServer { get; }

        public int Channel => CurrentServer.Id;

        public Player? Character { get; private set; }

        public Player OnlinedCharacter => Character!;

        public int CharacterId => Character?.Id ?? 0;

        public ITradeServer? TradeServer { get; set; }

        public IClientCulture CurrentCulture { get; set; } = ClientCulture.SystemCulture;
        public NPCConversationManager? NPCConversationManager { get; set; }

        public bool IsOnlined => true;

        public bool IsActive => true;

        public bool IsServerTransition => false;

        public AccountInfoModel? AccountEntity { get; set; } = new AccountInfoModel
        {
            Id = 0,
            Name = "FakeAccount",
            Characterslots = 3,
            GMLevel = 0,
            Birthday = DateTime.MinValue,
        };

        public int AccountId => 0;

        public string AccountName => "FakeAccount";

        public int AccountGMLevel => 0;

        public int Language { get; set; }

        public ISocketServer CurrentServerBase => CurrentServer;

        public long SessionId => 0;

        public IChannel NettyChannel => null!;

        public Hwid? Hwid { get; set; }

        public string RemoteAddress => "0.0.0.0";

        public DateTimeOffset LastPacket => DateTimeOffset.UtcNow;

        public Task ChangeChannel(int channel)
        {
            return Task.CompletedTask;
        }

        public bool CheckBirthday(DateTime date)
        {
            return true;
        }

        public bool CheckBirthday(int date)
        {
            return true;
        }

        public void CloseSession()
        {
        }

        public Task CloseSocket()
        {
            return Task.CompletedTask;
        }

        public Task Disconnect(bool isShutdown, bool fromCashShop = false)
        {
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        public Task ForceDisconnect()
        {
            return Task.CompletedTask;
        }

        public Task<bool> GainCharacterSlot()
        {
            return Task.FromResult(true);
        }

        public int getChannel()
        {
            return Channel;
        }

        public WorldChannel getChannelServer() => CurrentServer;

        public string GetSessionRemoteHost()
        {
            return "0.0.0.0";
        }

        public Task LeaveTradeServer()
        {
            return Task.CompletedTask;
        }

        public Task<bool> EnterTradeServer(ITradeServer tradeServer)
        {
            return Task.FromResult(false);
        }

        public void PongReceived()
        {
        }

        public Task ProcessPacket(InPacket packet)
        {
            return Task.CompletedTask;
        }

        public void releaseClient()
        {
        }

        /// <summary>
        /// 假人没有真实客户端，不需要向自身发送数据包
        /// </summary>
        public Task SendPacket(Packet p)
        {
            return Task.CompletedTask;
        }

        public void SetAccount(AccountInfoModel accountEntity)
        {
            AccountEntity = accountEntity;
        }

        public Task SetCharacterOnSessionTransitionState(int cid)
        {
            return Task.CompletedTask;
        }

        public void SetPlayer(Player? player)
        {
            Character = player;
        }

        public Task tryacquireClient()
        {
            return Task.CompletedTask;
        }

        public Task LeaveWorld(bool saveBuff = true)
        {
            return Task.CompletedTask;
        }
    }
}
