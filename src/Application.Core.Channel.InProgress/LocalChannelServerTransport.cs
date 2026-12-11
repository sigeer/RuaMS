using Application.Core.Channel.Internal;
using Application.Core.Login;
using Application.Core.Login.ServerData;
using Application.Core.Login.ServerData.ExpeditionBossLog;
using Application.Core.Login.Services;
using Application.Core.ServerTransports;
using Application.Shared.Events;
using Application.Shared.Login;
using Application.Shared.Message;
using Application.Shared.Servers;
using Application.Shared.Team;
using Google.Protobuf;
using MapsterMapper;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Threading.Tasks;

namespace Application.Core.Channel.InProgress
{
    /// <summary>
    /// 登录服务器 与 频道服务器在同一个进程中时，直接与MasterServer交互
    /// </summary>
    public class LocalChannelServerTransport : IChannelServerTransport
    {
        readonly LoginService _loginService;
        readonly MasterServer _server;
        readonly ItemService _itemService;
        readonly NoteManager _noteService;
        readonly ShopManager _shopManager;
        readonly ReportService _msgService;
        readonly RankService _rankService;
        readonly InvitationService _invitationService;
        readonly ExpeditionManager _expeditionService;
        readonly PLifeDataManager _resourceService;
        readonly IMapper _mapper;
        readonly IServiceProvider _sp;
        public LocalChannelServerTransport(
            IServiceProvider sp,
            MasterServer server,
            LoginService loginService,
            ItemService itemService,
            NoteManager noteService,
            ShopManager shopManager,
            ReportService messageService,
            RankService rankService,
            InvitationService invitationService,
            ExpeditionManager expeditionService,
            PLifeDataManager resourceDataService,
            IMapper mapper)
        {
            _sp = sp;
            _server = server;
            _loginService = loginService;
            _itemService = itemService;
            _noteService = noteService;
            _shopManager = shopManager;
            _msgService = messageService;
            _mapper = mapper;
            _rankService = rankService;
            _invitationService = invitationService;
            _expeditionService = expeditionService;
            _resourceService = resourceDataService;
        }

        public Task SendAsync(int type, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
        public Task SendAsync(int type, IMessage message, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public async Task RegisterServer(List<ChannelConfig> channels, CancellationToken cancellationToken = default)
        {
            var channelServer = _server.ServiceProvider.GetRequiredService<WorldChannelServer>();
            var serverNode = new InProgressNodeServer(channelServer, channels);
            if (!_server.IsRunning)
            {
                await channelServer.HandleServerRegistered(new ProtoModel.RegisterServerResultProto
                {
                    StartChannel = -1,
                    Message = "中心服务器未启动"
                }, cancellationToken);
            }
            else
            {
                var channelId = _server.AddChannel(serverNode);
                await channelServer.HandleServerRegistered(new ProtoModel.RegisterServerResultProto
                {
                    StartChannel = channelId,
                    Config = _server.GetWorldConfig()
                }, cancellationToken);
            }
        }

        public Task CompleteChannelShutdown()
        {
            _server.OnChannelShutdown(_sp.GetRequiredService<WorldChannelServer>().NodeConfig.ServerName);
            return Task.CompletedTask;
        }

        public async Task DropWorldMessage(ProtoService.DropMessageRequest request)
        {
            await _server.DropWorldMessage(request.Type, request.Message, request.OnlyGM);
        }

        public long GetCurrentTime()
        {
            return _server.getCurrentTime();
        }

        public int GetCurrentTimestamp()
        {
            return _server.getCurrentTimestamp();
        }

        public bool IsGuildQueued(int guildId)
        {
            return _server.IsGuildQueued(guildId);
        }

        public void PutGuildQueued(int guildId)
        {
            _server.PutGuildQueued(guildId);
        }
        public void RemoveGuildQueued(int guildId)
        {
            _server.RemoveGuildQueued(guildId);
        }

        public async Task SendWorldConfig(ProtoModel.WorldConfig updatePatch)
        {
            await _server.UpdateWorldConfig(updatePatch);
        }

        public async Task BroadcastMessage(ProtoService.PacketRequest p)
        {
            await _server.BroadcastPacket(p);
        }

        public async Task SendTimer(int seconds)
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.HandleSetTimer, new ProtoModel.SetTimer { Seconds = seconds }), nameof(SendTimer));
        }

        public async Task RemoveTimer()
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.HandleRemoveTimer), nameof(RemoveTimer));
        }


        public IPEndPoint GetChannelEndPoint(int channel)
        {
            return _server.GetChannelIPEndPoint(channel);
        }

        public Task BatchSyncMap(List<ProtoModel.MapSyncProto> data)
        {
            return _server.Send(ctx => ctx.CharacterManager.BatchUpdateMap(data), nameof(BatchSyncMap));
        }

        public Task<AccountLoginStatus> UpdateAccountState(int accId, sbyte state)
        {
            // 频道侧发起的登出要连带把角色踢下线（商城/拍卖行里断线时频道已经没有 Player 可同步）。
            // 必须进命令循环：与角色快照同步串行，否则迟到的快照会把已下线角色写回在线。
            return _server.Send(ctx => ctx.UpdateAccountStateFromChannel(accId, state), nameof(UpdateAccountState));
        }

        public void SetCharacteridInTransition(string v, int cid)
        {
            _server.SetCharacteridInTransition(v, cid);
        }

        public bool HasCharacteridInTransition(string clientSession)
        {
            return _server.HasCharacteridInTransition(clientSession);
        }

        public ProtoModel.PlayerGetterProto? GetPlayerData(string clientSession, int cid)
        {
            return _loginService.PlayerLogin(clientSession, cid);
        }

        public bool CheckCharacterName(string name)
        {
            return _server.CharacterManager.CheckCharacterName(name);
        }

        public void SendBuffObject(int v, ProtoModel.PlayerBuffProto playerBuffSaveDto)
        {
            // void 接口：入队即可，不阻塞调用方
            _ = _server.Send(ctx => ctx.BuffManager.SaveBuff(v, playerBuffSaveDto), nameof(SendBuffObject));
        }
        public ProtoModel.PlayerBuffProto GetBuffObject(int id)
        {
            return _server.BuffManager.Get(id);
        }

        public Task SetPlayerOnlined(int id, int v)
        {
            // 与 UpdateAccountState / SyncPlayer 同一条串行通道：CompleteLogin 会清除 LoggedOut 标记
            return _server.Send(_ => _loginService.SetPlayerLogedIn(id, v), nameof(SetPlayerOnlined));
        }

        public ProtoModel.DropAllProto RequestAllReactorDrops()
        {
            return _server.DropDataManager.LoadAllReactorDrops();
        }

        public int[] RequestReactorSkillBooks()
        {
            return _itemService.LoadReactorSkillBooks();
        }

        public ProtoModel.SpecialCashItemListProto RequestSpecialCashItems()
        {
            return _itemService.LoadSpecialCashItems();
        }


        public ProtoService.GetMyGiftsResponse LoadPlayerGifts(ProtoService.GetMyGiftsRequest request)
        {
            return _server.GiftManager.LoadGifts(request);
        }
        public void ClearGifts(int[] giftIdArray)
        {
            _ = _server.Send(ctx => ctx.GiftManager.CommitRetrieveGift(giftIdArray), nameof(ClearGifts));
        }

        public async Task<bool> SendNormalNoteMessage(int senderId, string toName, string noteMessage)
        {
            return await _noteService.SendNormal(noteMessage, senderId, toName);
        }

        public ProtoModel.NoteProto? DeleteNoteMessage(int id)
        {
            return _noteService.SetRead(id);
        }

        public ProtoModel.ShopProto? GetShop(int id, bool isShopId)
        {
            return _shopManager.LoadFromDB(id, isShopId);
        }

        /// <summary>单进程模式：一元返回举报结果。</summary>
        public async Task<ProtoService.SendReportResponse> SendReport(ProtoService.SendReportRequest request)
        {
            return await _msgService.AddReport(request);
        }

        public ProtoService.LoadCharacterRankResponse LoadPlayerRanking(int topCount)
        {
            return _rankService.LoadPlayerRanking(topCount);
        }

        public int[][] GetMostSellerCashItems()
        {
            return _mapper.Map<int[][]>(_server.CashShopDataManager.GetMostSellerCashItems());
        }

        public ProtoService.OwlSearchRecordResponse GetOwlSearchedItems()
        {
            return _server.PlayerShopManager.GetOwlSearchedItems();
        }

        #region Team
        /// <summary>单进程模式：一元直接返回建队结果（不再推 OnTeamCreated）。</summary>
        public async Task<ProtoService.CreateTeamResponse> CreateTeam(ProtoService.CreateTeamRequest request)
        {
            return await _server.Send(ctx => Task.FromResult(ctx.TeamManager.CreateTeam(request)), nameof(CreateTeam));
        }

        /// <summary>单进程模式：一元返回变更结果码；成功时的成员广播在 UpdateParty 内部完成。</summary>
        public async Task<ProtoService.UpdateTeamResponse> SendUpdateTeam(int teamId, PartyOperation operation, int fromId, int toId, int reason)
        {
            return await _server.Send(ctx => ctx.TeamManager.UpdateParty(teamId, operation, fromId, toId, reason), nameof(SendUpdateTeam));
        }

        public ProtoService.GetTeamResponse GetTeam(int party)
        {
            return new ProtoService.GetTeamResponse() { Model = _server.TeamManager.GetTeamDto(party) };
        }

        #endregion

        #region Guild & Alliance
        public ProtoService.GetGuildResponse GetGuild(int id)
        {
            return new ProtoService.GetGuildResponse() { Model = _server.GuildManager.GetGuildFull(id) };
        }

        public async Task CreateGuild(ProtoService.CreateGuildRequest request)
        {
             await _server.Send(ctx => ctx.GuildManager.CreateGuild(request), nameof(CreateGuild));
        }

        public ProtoService.CreateAllianceCheckResponse CreateAllianceCheck(ProtoService.CreateAllianceCheckRequest request)
        {
            return _server.GuildManager.CreateAllianceCheck(request);
        }
        public async Task CreateAlliance(ProtoService.CreateAllianceRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.CreateAlliance(request), nameof(CreateAlliance));
        }

        public ProtoService.GetAllianceResponse GetAlliance(int id)
        {
            return new ProtoService.GetAllianceResponse { Model = _server.GuildManager.GetAllianceDto(id) };
        }

        public async Task BroadcastGuildMessage(int guildId, int v, string callout)
        {
            await _server.Send(ctx => ctx.GuildManager.SendGuildMessage(guildId, v, callout), nameof(BroadcastGuildMessage));
        }

        public async Task SendUpdateGuildGP(ProtoService.UpdateGuildGPRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateGuildGPAsync(request), nameof(SendUpdateGuildGP));
        }

        public async Task SendUpdateGuildRankTitle(ProtoService.UpdateGuildRankTitleRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateGuildRankTitle(request), nameof(SendUpdateGuildRankTitle));
        }

        public async Task SendUpdateGuildNotice(ProtoService.UpdateGuildNoticeRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateGuildNotice(request), nameof(SendUpdateGuildNotice));
        }

        public async Task SendUpdateGuildCapacity(ProtoService.UpdateGuildCapacityRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.IncreseGuildCapacity(request), nameof(SendUpdateGuildCapacity));
        }

        public async Task SendUpdateGuildEmblem(ProtoService.UpdateGuildEmblemRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateGuildEmblem(request), nameof(SendUpdateGuildEmblem));
        }

        public async Task SendGuildDisband(ProtoService.GuildDisbandRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.DisbandGuild(request), nameof(SendGuildDisband));
        }

        public async Task SendChangePlayerGuildRank(ProtoService.UpdateGuildMemberRankRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.ChangePlayerGuildRank(request), nameof(SendChangePlayerGuildRank));
        }

        public async Task SendGuildExpelMember(ProtoService.ExpelFromGuildRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.GuildExpelMember(request), nameof(SendGuildExpelMember));
        }

        public async Task SendPlayerLeaveGuild(ProtoService.LeaveGuildRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.PlayerLeaveGuild(request), nameof(SendPlayerLeaveGuild));
        }

        public async Task SendPlayerJoinGuild(ProtoService.JoinGuildRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.PlayerJoinGuild(request), nameof(SendPlayerJoinGuild));
        }


        public async Task SendGuildLeaveAlliance(ProtoService.GuildLeaveAllianceRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.GuildLeaveAlliance(request), nameof(SendGuildLeaveAlliance));
        }

        public async Task SendAllianceExpelGuild(ProtoService.AllianceExpelGuildRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.AllianceExpelGuild(request), nameof(SendAllianceExpelGuild));
        }

        public async Task SendChangeAllianceLeader(ProtoService.AllianceChangeLeaderRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.ChangeAllianceLeader(request), nameof(SendChangeAllianceLeader));
        }

        public async Task SendChangePlayerAllianceRank(ProtoService.ChangePlayerAllianceRankRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.ChangePlayerAllianceRank(request), nameof(SendChangePlayerAllianceRank));
        }

        public async Task SendIncreaseAllianceCapacity(ProtoService.IncreaseAllianceCapacityRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.IncreaseAllianceCapacity(request), nameof(SendIncreaseAllianceCapacity));
        }

        public async Task SendUpdateAllianceRankTitle(ProtoService.UpdateAllianceRankTitleRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateAllianceRankTitle(request), nameof(SendUpdateAllianceRankTitle));
        }

        public async Task SendUpdateAllianceNotice(ProtoService.UpdateAllianceNoticeRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.UpdateAllianceNotice(request), nameof(SendUpdateAllianceNotice));
        }

        public async Task SendAllianceDisband(ProtoService.DisbandAllianceRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.DisbandAlliance(request), nameof(SendAllianceDisband));
        }

        public async Task AllianceBroadcastPlayerInfo(ProtoService.AllianceBroadcastPlayerInfoRequest request)
        {
            await _server.Send(ctx => ctx.GuildManager.AllianceBroadcastPlayerInfo(request), nameof(AllianceBroadcastPlayerInfo));
        }
        #endregion

        #region ChatRoom
        /// <summary>单进程模式：一元返回入房结果。</summary>
        public async Task<ProtoService.JoinChatRoomResponse> SendPlayerJoinChatRoom(ProtoService.JoinChatRoomRequest request)
        {
            return await _server.Send(ctx => ctx.ChatRoomManager.JoinChatRoom(request), nameof(SendPlayerJoinChatRoom));
        }

        /// <summary>单进程模式：一元返回离房结果。</summary>
        public async Task<ProtoService.LeaveChatRoomResponse> SendPlayerLeaveChatRoom(ProtoService.LeaveChatRoomRequest request)
        {
            return await _server.Send(ctx => ctx.ChatRoomManager.LeaveChatRoom(request), nameof(SendPlayerLeaveChatRoom));
        }

        public async Task SendChatRoomMesage(ProtoService.SendChatRoomMessageRequest request)
        {
            await _server.Send(ctx => ctx.ChatRoomManager.SendMessage(request), nameof(SendChatRoomMesage));
        }

        /// <summary>单进程模式：一元返回房间 id。</summary>
        public async Task<ProtoService.CreateChatRoomResponse> SendCreateChatRoom(ProtoService.CreateChatRoomRequest request)
        {
            var roomId = await _server.Send(ctx => ctx.ChatRoomManager.CreateChatRoom(request), nameof(SendCreateChatRoom));
            return new ProtoService.CreateChatRoomResponse { RoomId = roomId };
        }
        #endregion

        public async Task SendInvitation(ProtoService.CreateInviteRequest request)
        {
            await _invitationService.AddInvitation(request);
        }

        public async Task AnswerInvitation(ProtoService.AnswerInviteRequest request)
        {
            await _invitationService.AnswerInvitation(request);
        }

        public void RegisterExpedition(ProtoModel.ExpeditionRegistry request)
        {
            _expeditionService.RegisterExpedition(request);
        }

        public ProtoService.ExpeditionCheckResponse CanStartExpedition(ProtoService.ExpeditionCheckRequest expeditionCheckRequest)
        {
            return _expeditionService.CanStartExpedition(expeditionCheckRequest);
        }


        /// <summary>单进程模式：一元返回领卡结果。</summary>
        public async Task<ProtoService.ReceiveNewYearCardResponse> ReceiveNewYearCard(ProtoService.ReceiveNewYearCardRequest request)
        {
            return await _server.Send(ctx => ctx.NewYearCardManager.ReceiveNewYearCard(request), nameof(ReceiveNewYearCard));
        }

        /// <summary>单进程模式：一元返回寄卡结果。</summary>
        public async Task<ProtoService.SendNewYearCardResponse> SendNewYearCard(ProtoService.SendNewYearCardRequest request)
        {
            return await _server.Send(ctx => ctx.NewYearCardManager.SendNewYearCard(request), nameof(SendNewYearCard));
        }

        /// <summary>单进程模式：一元返回需移除的卡片列表。</summary>
        public async Task<ProtoService.DiscardNewYearCardResponse> SendDiscardNewYearCard(ProtoService.DiscardNewYearCardRequest request)
        {
            return await _server.Send(ctx => ctx.NewYearCardManager.DiscardNewYearCard(request), nameof(SendDiscardNewYearCard));
        }

        public Task<ProtoService.SetFlyResponse> SendSetFly(ProtoService.SetFlyRequest setFlyRequest)
        {
            return _server.Send(ctx => ctx.AccountManager.SetFly(setFlyRequest), nameof(SendSetFly));
        }

        public async Task SendReloadEvents(ProtoService.ReloadEventsRequest reloadEventsRequest)
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.HandleWorldEventReload, reloadEventsRequest), nameof(SendReloadEvents));
        }

        public ProtoService.CreateTVMessageResponse BroadcastTV(ProtoService.CreateTVMessageRequest request)
        {
            return _itemService.BroadcastTV(request);
        }

        public ProtoService.UseItemMegaphoneResponse SendItemMegaphone(ProtoService.UseItemMegaphoneRequest request)
        {
            return _itemService.BroadcastItemMegaphone(request);
        }

        public ProtoModel.DropAllProto RequestDropData()
        {
            return _server.DropDataManager.LoadMobDropDto();
        }

        public ProtoService.QueryMonsterCardDataResponse RequestMonsterCardData()
        {
            return _itemService.LoadMonsterCard();
        }

        public ProtoService.QueryRankedGuildsResponse RequestRankedGuilds()
        {
            return _server.GuildManager.LoadRankedGuilds();
        }

        public ProtoService.GetPLifeByMapIdResponse RequestPLifeByMapId(ProtoService.GetPLifeByMapIdRequest request)
        {
            return _resourceService.LoadMapPLife(request);
        }

        public ProtoService.GetAllPLifeResponse GetAllPLife(ProtoService.GetAllPLifeRequest request)
        {
            return _resourceService.GetAllPLife();
        }

        public async Task SendCreatePLife(ProtoService.CreatePLifeRequest createPLifeRequest)
        {
            await _resourceService.CreatePLife(createPLifeRequest);
        }

        public async Task SendRemovePLife(ProtoService.RemovePLifeRequest removePLifeRequest)
        {
            await _resourceService.RemovePLife(removePLifeRequest);
        }

        public Task<ProtoService.BuyCashItemResponse> SendBuyCashItem(ProtoService.BuyCashItemRequest buyCashItemRequest)
        {
            return _server.Send(ctx => ctx.CashShopDataManager.BuyCashItem(buyCashItemRequest), nameof(SendBuyCashItem));
        }

        /// <summary>只读：商城状态，不进命令循环</summary>
        public ProtoService.CashShopStateResponse GetCashShopState(ProtoService.CashShopStateRequest request)
        {
            return _server.CashShopManager.GetState(request);
        }

        public Task<ProtoService.GainCashResponse> GainCash(ProtoService.GainCashRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.GainCash(request), nameof(GainCash));
        }

        public Task<ProtoService.TakeCashItemResponse> TakeCashItem(ProtoService.TakeCashItemRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.TakeCashItem(request), nameof(TakeCashItem));
        }

        public Task<ProtoService.PutCashItemResponse> PutCashItem(ProtoService.PutCashItemRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.PutCashItem(request), nameof(PutCashItem));
        }

        public Task<ProtoService.BuyQuestItemResponse> BuyQuestItem(ProtoService.BuyQuestItemRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.BuyQuestItem(request), nameof(BuyQuestItem));
        }

        public Task<ProtoService.AddCashItemsResponse> AddCashItems(ProtoService.AddCashItemsRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.AddCashItems(request), nameof(AddCashItems));
        }

        public Task<ProtoService.UseCashShopSurpriseResponse> UseCashShopSurprise(ProtoService.UseCashShopSurpriseRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.UseCashShopSurprise(request), nameof(UseCashShopSurprise));
        }

        public Task<ProtoService.UpdateWishListResponse> UpdateCashWishList(ProtoService.UpdateWishListRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.UpdateWishList(request), nameof(UpdateCashWishList));
        }

        public Task<ProtoService.GainSlotResponse> GainInventorySlots(ProtoService.GainInventorySlotsRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.GainInventorySlots(request), nameof(GainInventorySlots));
        }

        public Task<ProtoService.GainSlotResponse> GainStorageSlots(ProtoService.GainStorageSlotsRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.GainStorageSlots(request), nameof(GainStorageSlots));
        }

        public Task<ProtoService.GainSlotResponse> GainCharacterSlots(ProtoService.GainCharacterSlotsRequest request)
        {
            return _server.Send(ctx => ctx.CashShopManager.GainCharacterSlots(request), nameof(GainCharacterSlots));
        }

        /// <summary>只读：雇佣商店详情</summary>
        public ProtoModel.RemoteHiredMerchantProto LoadPlayerHiredMerchant(ProtoService.GetPlayerHiredMerchantRequest getPlayerShopRequest)
        {
            return _server.PlayerShopManager.GetPlayerHiredMerchant(getPlayerShopRequest);
        }

        public void SyncPlayerShop(ProtoService.SyncPlayerShopRequest request)
        {
            // void 接口：入队即可，不阻塞调用方
            _ = _server.Send(ctx => ctx.PlayerShopManager.SyncPlayerStorage(request), nameof(SyncPlayerShop));
        }

        public Task<ProtoService.CommitRetrievedResponse> CommitRetrievedFromFredrick(ProtoService.CommitRetrievedRequest commitRetrievedRequest)
        {
            return _server.Send(ctx => ctx.PlayerShopManager.CommitRetrieve(commitRetrievedRequest), nameof(CommitRetrievedFromFredrick));
        }


        public Task BatchSyncPlayerShop(ProtoService.BatchSyncPlayerShopRequest request)
        {
            return _server.Send(ctx =>
            {
                foreach (var item in request.List)
                {
                    ctx.PlayerShopManager.SyncPlayerStorage(item);
                }
            }, nameof(BatchSyncPlayerShop));
        }

        /// <summary>只读：猫头鹰搜索结果</summary>
        public ProtoService.OwlSearchResponse SendOwlSearch(ProtoService.OwlSearchRequest request)
        {
            return _server.PlayerShopManager.OwlSearch(request);
        }

        /// <summary>单进程模式：一元返回监视开关结果。</summary>
        public async Task<ProtoService.ToggleMonitorPlayerResponse> SetMonitor(ProtoService.ToggleMonitorPlayerRequest toggleMonitorPlayerRequest)
        {
            return await _server.Send(ctx => ctx.SystemManager.ToggleMonitor(toggleMonitorPlayerRequest), nameof(SetMonitor));
        }

        public ProtoModel.MonitorDataWrapperProto LoadMonitor()
        {
            return _server.SystemManager.LoadMonitorData();
        }

        /// <summary>单进程模式：一元返回自动封号忽略开关结果。</summary>
        public async Task<ProtoService.ToggleAutoBanIgnoreResponse> SetAutoBanIgnored(ProtoService.ToggleAutoBanIgnoreRequest toggleAutoBanIgnoreRequest)
        {
            return await _server.Send(ctx => ctx.SystemManager.ToggleAutoBanIgnored(toggleAutoBanIgnoreRequest), nameof(SetAutoBanIgnored));
        }

        public ProtoModel.AutoBanIgnoredWrapperProto LoadAutobanIgnoreData()
        {
            return _server.SystemManager.LoadAutobanIgnoreData();
        }

        /// <summary>单进程模式：一元返回封号结果。</summary>
        public async Task<ProtoService.BanResponse> Ban(ProtoService.BanRequest banRequest)
        {
            return await _server.Send(ctx => ctx.AccountBanManager.Ban(banRequest), nameof(Ban));
        }

        /// <summary>单进程模式：一元返回解封结果。</summary>
        public async Task<ProtoService.UnbanResponse> Unban(ProtoService.UnbanRequest unbanRequest)
        {
            return await _server.Send(ctx => ctx.AccountBanManager.Unban(unbanRequest), nameof(Unban));
        }

        /// <summary>单进程模式：一元返回设置 GM 等级的结果。</summary>
        public async Task<ProtoService.SetGmLevelResponse> SetGmLevel(ProtoService.SetGmLevelRequest setGmLevelRequest)
        {
            return await _server.Send(ctx => ctx.AccountManager.SetGmLevel(setGmLevelRequest), nameof(SetGmLevel));
        }

        public ProtoService.ShowOnlinePlayerResponse GetOnlinedPlayers()
        {
            return _server.CharacterManager.GetOnlinedPlayers();
        }

        /// <summary>单进程模式：一元返回传送结果。</summary>
        public async Task<ProtoService.WrapPlayerByNameResponse> WarpPlayerByName(ProtoService.WrapPlayerByNameRequest wrapPlayerByNameRequest)
        {
            return await _server.Send(ctx => ctx.CrossServerService.WarpPlayerByName(wrapPlayerByNameRequest), nameof(WarpPlayerByName));
        }

        /// <summary>单进程模式：一元返回召唤结果。</summary>
        public async Task<ProtoService.SummonPlayerByNameResponse> SummonPlayerByName(ProtoService.SummonPlayerByNameRequest summonPlayerByNameRequest)
        {
            return await _server.Send(ctx => ctx.CrossServerService.SummonPlayerByName(summonPlayerByNameRequest), nameof(SummonPlayerByName));
        }

        /// <summary>单进程模式：一元返回断开结果。</summary>
        public async Task<ProtoService.DisconnectPlayerByNameResponse> DisconnectPlayerByName(ProtoService.DisconnectPlayerByNameRequest request)
        {
            return await _server.Send(ctx => ctx.CrossServerService.DisconnectPlayerByName(request), nameof(DisconnectPlayerByName));
        }

        public ProtoModel.GetAllClientInfo GetOnliendClientInfo()
        {
            return _server.AccountManager.GetOnliendClientInfo();
        }

        public ProtoModel.GacheponDataProto GetGachaponData()
        {
            return _server.GachaponManager.GetGachaponData();
        }

        public Task<ProtoService.NameChangeResponse> ReigsterNameChange(ProtoService.NameChangeRequest nameChangeRequest)
        {
            return _server.Send(ctx => ctx.CharacterManager.ChangeName(nameChangeRequest), nameof(ReigsterNameChange));
        }

        public Task BatchSyncPlayer(List<ProtoModel.PlayerSaveProto> data, bool saveDB = false)
        {
            // 进命令循环：多进程模式下这是 gRPC 入口，同样走 Send。
            // saveDB 的落库请求在命令内部直接登记，不能再 Send（会重入）。
            return _server.Send(ctx => ctx.CharacterManager.BatchUpdateOrSave(data, saveDB), nameof(BatchSyncPlayer));
        }

        public Task SyncPlayer(ProtoModel.PlayerSaveProto data, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown, bool saveDB = false)
        {
            return _server.Send(ctx => ctx.CharacterManager.UpdateOrSave(data, trigger, saveDB), nameof(SyncPlayer));
        }

        /// <summary>单进程模式：与多进程的一元 RPC 语义一致，直接取回结果。</summary>
        public async Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyRequest request)
        {
            return await _server.Send(ctx => ctx.BuddyManager.AddBuddyByName(request), nameof(SendAddBuddyRequest));
        }

        /// <summary>单进程模式：一元。</summary>
        public async Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyByIdRequest request)
        {
            return await _server.Send(ctx => ctx.BuddyManager.AddBuddyById(request), nameof(SendAddBuddyRequest));
        }


        public async Task SendBuddyMessage(ProtoModel.SendBuddyNoticeMessageProto request)
        {
            await _server.Send(ctx => ctx.BuddyManager.BroadcastNoticeMessage(request), nameof(SendBuddyMessage));
        }

        /// <summary>单进程模式：一元取回结果码。</summary>
        public async Task<ProtoService.DeleteBuddyResponse> SendDeleteBuddy(ProtoService.DeleteBuddyRequest request)
        {
            return await _server.Send(ctx => ctx.BuddyManager.DeleteBuddy(request), nameof(SendDeleteBuddy));
        }

        public async Task SendWhisper(ProtoService.SendWhisperMessageRequest request)
        {
            await _server.Send(ctx => ctx.BuddyManager.SendWhisper(request), nameof(SendWhisper));
        }

        /// <summary>单进程模式：一元取回查询结果。</summary>
        public async Task<ProtoService.GetLocationResponse> GetLocation(ProtoService.GetLocationRequest request)
        {
            return await _server.Send(ctx => ctx.BuddyManager.GetLocation(request), nameof(GetLocation));
        }


        public async Task ShutdownMaster(ProtoService.ShutdownMasterRequest request)
        {
            await _server.Shutdown(request.DelaySeconds);
            await _server.DropWorldMessage(0, $"服务器将在 {TimeSpan.FromSeconds(request.DelaySeconds).ToString()} 后停止。");
        }


        public Task<ProtoService.UseCdkResponse> UseCdk(ProtoService.UseCdkRequest useCdkRequest)
        {
            return _server.Send(ctx => ctx.RewardManager.UseCdk(useCdkRequest), nameof(UseCdk));
        }

        public ProtoModel.ServerStateProto GetServerState()
        {
            return _server.GetServerStats();
        }

        public void HealthCheck(ProtoModel.MonitorData data)
        {
            _server.ChannelNodeList[_server.ServiceProvider.GetRequiredService<WorldChannelServer>().InstanceName].HealthCheck(data);
        }

        public Task<bool> GainCharacterSlot(int accountId)
        {
            return _server.Send(ctx => ctx.AccountManager.GainCharacterSlot(accountId), nameof(GainCharacterSlot));
        }

        public async Task SendGuildPacket(ProtoService.GuildPacketRequest guildPacketRequest)
        {
            await _server.Send(ctx => ctx.GuildManager.SendGuildPacket(guildPacketRequest), nameof(SendGuildPacket));
        }

        public async Task SendMultiChatAsync(int type, string fromName, string msg, int[] receivers)
        {
            if (type == 0)
                await _server.Send(ctx => ctx.BuddyManager.SendBuddyChatAsync(fromName, msg, receivers), nameof(SendMultiChatAsync));
            else if (type == 1)
                await _server.Send(ctx => ctx.TeamManager.SendTeamChatAsync(fromName, msg), nameof(SendMultiChatAsync));
            else if (type == 2)
                await _server.Send(ctx => ctx.GuildManager.SendGuildChatAsync(fromName, msg), nameof(SendMultiChatAsync));
            else if (type == 3)
                await _server.Send(ctx => ctx.GuildManager.SendAllianceChatAsync(fromName, msg), nameof(SendMultiChatAsync));
        }

        public async Task SaveAllNotifyAsync()
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.SaveAll), nameof(SaveAllNotifyAsync));
        }

        public async Task DisconnectAllNotifyAsync()
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.DisconnectAll), nameof(DisconnectAllNotifyAsync));
        }

        public async Task<ProtoService.CreatePackageResponse> CreateDueyPackage(ProtoService.CreatePackageRequest request)
        {
            return await _server.DueyManager.CreateDueyPackage(request);
        }

        /// <summary>单进程模式：与多进程的一元 RPC 语义一致，直接取回校验结果。</summary>
        public async Task<ProtoService.TakeDueyPackageResponse> TakeDueyPackage(ProtoService.TakeDueyPackageRequest request)
        {
            return await _server.Send(ctx => ctx.DueyManager.TakeDueyPackage(request), nameof(TakeDueyPackage));
        }

        /// <summary>单进程模式：一元取回结果码。</summary>
        public async Task<ProtoService.RemovePackageResponse> RequestRemovePackage(ProtoService.RemovePackageRequest request)
        {
            return await _server.Send(ctx => ctx.DueyManager.RemovePackage(request), nameof(RequestRemovePackage));
        }

        /// <summary>
        /// 单进程模式：直接进 master 命令循环取结果并返回（与多进程的一元 RPC 语义一致）。
        /// </summary>
        public async Task<ProtoService.GetPlayerDueyPackageResponse> GetDueyPackagesByPlayerId(ProtoService.GetPlayerDueyPackageRequest request)
        {
            return await _server.Send(ctx => ctx.DueyManager.GetPlayerDueyPackages(request), nameof(GetDueyPackagesByPlayerId));
        }

        public async Task TakeDueyPackageCommit(ProtoService.TakeDueyPackageCommitRequest request)
        {
            await _server.Send(ctx => ctx.DueyManager.TakeDueyPackageCommit(request), nameof(TakeDueyPackageCommit));
        }

        /// <summary>只读：MTS 分页查询</summary>
        public Task<ProtoService.ChangePageResponse> ChangeMTSPage(ProtoService.ChangePageRequest request)
        {
            return Task.FromResult(_server.MTSManager.ChangePage(request));
        }

        public Task<ProtoService.SaleItemResponse> SaleMTSItem(ProtoService.SaleItemRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.SaleItem(request), nameof(SaleMTSItem));
        }

        public Task<ProtoService.CancelSaleItemResponse> CancelMTSSale(ProtoService.CancelSaleItemRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.CancelSaleItem(request), nameof(CancelMTSSale));
        }

        public Task<ProtoService.AddItemToCartResponse> AddMTSCartItem(ProtoService.AddItemToCartRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.AddItemToCart(request), nameof(AddMTSCartItem));
        }

        public Task<ProtoService.RemoveItemFromCartResponse> RemoveMTSCartItem(ProtoService.RemoveItemFromCartRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.RemoveItemFromCart(request), nameof(RemoveMTSCartItem));
        }

        public Task<ProtoService.TakeItemResponse> TakeMTSItem(ProtoService.TakeItemRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.TakeItem(request), nameof(TakeMTSItem));
        }

        public Task<ProtoService.BuyResponse> BuyMTSItem(ProtoService.BuyRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.Buy(request), nameof(BuyMTSItem));
        }

        public Task<ProtoService.MTSOperationResponse> RegisterMTSWanted(ProtoService.WantedRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.RegisterWanted(request), nameof(RegisterMTSWanted));
        }

        public Task<ProtoService.MTSOperationResponse> CancelMTSWanted(ProtoService.ProductRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.CancelWanted(request), nameof(CancelMTSWanted));
        }

        public Task<ProtoService.MTSOperationResponse> FulfillMTSWanted(ProtoService.FulfillWantedRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.FulfillWanted(request), nameof(FulfillMTSWanted));
        }

        /// <summary>只读：求购列表查询</summary>
        public Task<ProtoService.MTSOperationResponse> LoadMTSWanted(ProtoService.ProductRequest request)
        {
            return Task.FromResult(_server.MTSManager.LoadWanted(request));
        }

        public Task<ProtoService.SaleItemResponse> RegisterMTSAuction(ProtoService.SaleItemRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.RegisterAuction(request), nameof(RegisterMTSAuction));
        }

        public Task<ProtoService.MTSOperationResponse> BidMTSAuction(ProtoService.BidRequest request)
        {
            return _server.Send(ctx => ctx.MTSManager.BidAuction(request), nameof(BidMTSAuction));
        }

        /// <summary>单进程模式：一元返回关监狱结果。</summary>
        public async Task<ProtoService.CreateJailResponse> JailPlayer(ProtoService.CreateJailRequest request)
        {
            return await _server.Send(ctx => ctx.CharacterManager.JailPlayer(request), nameof(JailPlayer));
        }

        /// <summary>单进程模式：一元返回解除监狱结果。</summary>
        public async Task<ProtoService.CreateUnjailResponse> UnjailPlayer(ProtoService.CreateUnjailRequest request)
        {
            return await _server.Send(ctx => ctx.CharacterManager.UnjailPlayer(request), nameof(UnjailPlayer));
        }

        public async Task SendRemoveDoor(int ownerId)
        {
            await _server.Send(ctx => ctx.Transport.BroadcastMessageN(ChannelRecvCode.OnDoorRemoved), nameof(SendRemoveDoor));
        }

        public async Task AntiMacroNotify(ProtoModel.AntiMacroNotifyMessageProto message)
        {
            await _server.ProcessAntiMacroPenalty(message);
        }

        public Task<ProtoModel.GetRewardsResponse> GetActiveRewards(ProtoModel.GetRewardsRequest request)
        {
            return _server.RewardManager.GetActiveRewards(request);
        }

        public Task<ProtoService.UseCdkResponse> TakeReward(ProtoService.UseIdRequest request)
        {
            return _server.Send(ctx => ctx.RewardManager.UseId(request), nameof(TakeReward));
        }
    }
}
