using Application.Core.Channel;
using Application.Core.Channel.Configs;
using Application.Core.Channel.Internal;
using Application.Shared.Events;
using Application.Shared.Login;
using Application.Shared.Message;
using Application.Shared.Servers;
using Application.Shared.Team;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Net;

namespace Application.Core.ServerTransports
{
    public class DefaultChannelServerTransport : IChannelServerTransport
    {
        readonly ProtoService.SystemService.SystemServiceClient _systemClient;
        readonly ProtoService.GameService.GameServiceClient _gameClient;
        readonly ProtoService.SyncService.SyncServiceClient _syncClient;
        readonly ProtoService.GuildService.GuildServiceClient _guildClient;
        readonly ProtoService.AllianceService.AllianceServiceClient _allianceClient;
        readonly ProtoService.DataService.DataServiceClient _dataClient;
        readonly ProtoService.ItemService.ItemServiceClient _itemClient;
        readonly ProtoService.CashService.CashServiceClient _cashClient;
        readonly ProtoService.TeamService.TeamServiceClient _teamClient;
        readonly ProtoService.DueyService.DueyServiceClient _dueyClient;
        readonly ProtoService.MTSService.MTSServiceClient _mtsClient;
        readonly ProtoService.BuddyService.BuddyServiceClient _buddyClient;
        readonly ProtoService.NewYearCardService.NewYearCardServiceClient _newYearCardClient;
        readonly ProtoService.ChatRoomService.ChatRoomServiceClient _chatRoomClient;
        readonly ProtoService.AdminService.AdminServiceClient _adminClient;
        readonly ProtoService.ReportService.ReportServiceClient _reportClient;
        readonly ProtoService.JailService.JailServiceClient _jailClient;

        Lazy<InternalSession> _internalSession;
        public InternalSession InternalSession => _internalSession.Value;

        readonly ChannelNodeConfig _config;
        IServiceProvider _sp;
        public DefaultChannelServerTransport(
            IServiceProvider sp,
            IOptions<ChannelNodeConfig> options,
            ProtoService.SystemService.SystemServiceClient systemClient,
            ProtoService.GameService.GameServiceClient gameClient,
            ProtoService.SyncService.SyncServiceClient syncClient,
            ProtoService.GuildService.GuildServiceClient guildClient,
            ProtoService.AllianceService.AllianceServiceClient allianceClient,
            ProtoService.DataService.DataServiceClient dataClient,
            ProtoService.ItemService.ItemServiceClient itemClient,
            ProtoService.CashService.CashServiceClient cashClient,
            ProtoService.TeamService.TeamServiceClient teamClient,
            ProtoService.DueyService.DueyServiceClient dueyClient,
            ProtoService.MTSService.MTSServiceClient mtsClient,
            ProtoService.BuddyService.BuddyServiceClient buddyClient,
            ProtoService.NewYearCardService.NewYearCardServiceClient newYearCardClient,
            ProtoService.ChatRoomService.ChatRoomServiceClient chatRoomClient,
            ProtoService.AdminService.AdminServiceClient adminClient,
            ProtoService.ReportService.ReportServiceClient reportClient,
            ProtoService.JailService.JailServiceClient jailClient)
        {
            _sp = sp;
            _config = options.Value;
            _systemClient = systemClient;
            _gameClient = gameClient;
            _syncClient = syncClient;
            _guildClient = guildClient;
            _allianceClient = allianceClient;
            _dataClient = dataClient;
            _itemClient = itemClient;
            _cashClient = cashClient;
            _teamClient = teamClient;

            _internalSession = new Lazy<InternalSession>(() => new InternalSession(_sp.GetRequiredService<WorldChannelServer>()));
            _dueyClient = dueyClient;
            _mtsClient = mtsClient;
            _buddyClient = buddyClient;
            _newYearCardClient = newYearCardClient;
            _chatRoomClient = chatRoomClient;
            _adminClient = adminClient;
            _reportClient = reportClient;
            _jailClient = jailClient;
        }

        public async Task SendAsync(int type, CancellationToken cancellationToken = default)
        {
            await InternalSession.SendAsync(type, cancellationToken);
        }
        public async Task SendAsync(int type, IMessage message, CancellationToken cancellationToken = default)
        {
            await InternalSession.SendAsync(type, message, cancellationToken);
        }

        public long GetCurrentTime()
        {
            return _systemClient.GetCurrentTime(new Google.Protobuf.WellKnownTypes.Empty()).Value;
        }

        public int GetCurrentTimestamp()
        {
            return (int)_systemClient.GetCurrentTimestamp(new Google.Protobuf.WellKnownTypes.Empty()).Value;
        }

        public async Task BroadcastMessage(ProtoService.PacketRequest p)
        {
            await InternalSession.SendAsync(ChannelSendCode.BroadcastPacket, p);
        }

        public async Task SendWorldConfig(ProtoModel.WorldConfig updatePatch)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateWorldConfig, updatePatch);
        }

        public IPEndPoint GetChannelEndPoint(int channel)
        {
            var res = _systemClient.GetChannelEndPoint(new ProtoService.GetChannelEndPointRequest { Channel = channel });
            return new IPEndPoint(new IPAddress(res.Address.ToByteArray()), res.Port);
        }

        public ProtoModel.PlayerGetterProto GetPlayerData(string clientSession, int cid)
        {
            return _syncClient.GetPlayerObject(new ProtoService.GetPlayerByLoginRequest { ClientSession = clientSession, CharacterId = cid }).Data;
        }

        public async Task SendTimer(int seconds)
        {
            await InternalSession.SendAsync(ChannelSendCode.SetTimer, new ProtoModel.SetTimer { Seconds = seconds });
        }
        public async Task RemoveTimer()
        {
            await InternalSession.SendAsync(ChannelSendCode.RemoveTimer);
        }

        public async Task RegisterServer(List<ChannelConfig> channels, CancellationToken cancellationToken)
        {
            var streamingCall = _systemClient.Connect();
            InternalSession.Connect(streamingCall);

            var req = new ProtoService.RegisterServerRequest { ServerName = _config.ServerName, ServerHost = _config.ServerHost };
            req.Channels.AddRange(channels.Select(x => new ProtoModel.RegisterChannelConfigProto { Port = x.Port, MaxSize = x.MaxSize }));

            await InternalSession.SendAsync(ChannelSendCode.RegisterChannel, req, cancellationToken);
        }

        public async Task CompleteChannelShutdown()
        {
            await InternalSession.DisconnectAsync();
        }

        public async Task DropWorldMessage(ProtoService.DropMessageRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.DropMessage, request);
        }

        public void RemoveGuildQueued(int guildId)
        {
            _dataClient.RemoveGuildQueued(new ProtoService.GuildQueueRequest { GuildId = guildId });
        }

        public bool IsGuildQueued(int guildId)
        {
            return _dataClient.IsGuildQueued(new ProtoService.GuildQueueRequest { GuildId = guildId }).Value;
        }

        public void PutGuildQueued(int guildId)
        {
            _dataClient.PutGuildQueued(new ProtoService.GuildQueueRequest { GuildId = guildId });
        }

        /// <summary>建队：一元拿回结果（含队伍 DTO）。</summary>
        public async Task<ProtoService.CreateTeamResponse> CreateTeam(ProtoService.CreateTeamRequest request)
        {
            return await _teamClient.CreateTeamAsync(request);
        }

        public async Task<AccountLoginStatus> UpdateAccountState(int accId, sbyte state)
        {
            var res = await _syncClient.UpdateAccountStateAsync(new ProtoService.UpdateAccountStateRequest { AccId = accId, State = state });
            return new AccountLoginStatus(res.State, res.Time.ToDateTimeOffset());
        }

        public void SetCharacteridInTransition(string v, int cid)
        {
            _syncClient.SetCharacterTransition(new ProtoService.SetClientCharacterTransitionRequest { CharacterId = cid, ClientSession = v });
        }

        public bool HasCharacteridInTransition(string clientSession)
        {
            return _syncClient.HasCharacterInTransition(new ProtoService.CheckCharacterInTransitionRequest { ClientSession = clientSession }).Value;
        }

        public bool CheckCharacterName(string name)
        {
            return _gameClient.CheckCharacterName(new ProtoService.CheckCharacterNameRequest { Name = name }).Value;
        }

        public void SendBuffObject(int v, ProtoModel.PlayerBuffProto playerBuffSaveDto)
        {
            _syncClient.PushPlayerBuffers(new ProtoService.PushPlayerBuffsRequest { CharacterId = v, Data = playerBuffSaveDto });
        }

        public ProtoModel.PlayerBuffProto GetBuffObject(int id)
        {
            return _syncClient.GetPlayerBuffers(new ProtoService.GetPlayerBufferRequest { CharacterId = id });
        }

        public async Task SetPlayerOnlined(int id, int channelId)
        {
            // 与 SyncPlayer / UpdateAccountState 一组：三者必须同序，见 SyncPlayer 的说明
            await _syncClient.CompleteLoginAsync(new ProtoService.CompleteLoginRequest { CharacterId = id, Channel = channelId });
        }

        public ProtoModel.DropAllProto RequestAllReactorDrops()
        {
            return _gameClient.LoadReactorDropData(new Empty());
        }

        public int[] RequestReactorSkillBooks()
        {
            return _gameClient.LoadReactorSkillBookData(new Empty()).IdList.ToArray();
        }

        public ProtoModel.SpecialCashItemListProto RequestSpecialCashItems()
        {
            return _cashClient.LoadSpecialItems(new Empty());
        }

        public ProtoService.GetMyGiftsResponse LoadPlayerGifts(ProtoService.GetMyGiftsRequest request)
        {
            return _cashClient.LoadGifts(request);
        }

        public void ClearGifts(int[] giftIdArray)
        {
            var req = new ProtoService.CommitRetrieveGiftRequest();
            req.IdList.AddRange(giftIdArray);
            _cashClient.CommitRetrieveGift(req);
        }

        public async Task<bool> SendNormalNoteMessage(int senderId, string toName, string noteMessage)
        {
            return (await _gameClient.SendNoteAsync(new ProtoService.SendNormalNoteRequest { FromId = senderId, Message = noteMessage, ToName = toName })).Value;
        }

        public ProtoModel.NoteProto? DeleteNoteMessage(int id)
        {
            return _gameClient.SetNoteRead(new ProtoService.SetNoteReadRequest { Id = id }).Data;
        }

        public ProtoModel.ShopProto? GetShop(int id, bool isShopId)
        {
            return _gameClient.GetShop(new ProtoService.GetShopRequest { Id = id, IsShopId = isShopId }).Data;
        }

        public ProtoService.LoadCharacterRankResponse LoadPlayerRanking(int topCount)
        {
            return _gameClient.LoadCharacterRank(new ProtoService.LoadCharacterRankRequest { Count = topCount });
        }

        public int[][] GetMostSellerCashItems()
        {
            return _cashClient.LoadMosterSellItems(new Empty()).Tabs.Select(x => x.ItemIdList.ToArray()).ToArray();
        }

        public ProtoService.OwlSearchRecordResponse GetOwlSearchedItems()
        {
            return _itemClient.LoadOwlSearchRecords(new Empty());
        }

        public ProtoService.OwlSearchResponse SendOwlSearch(ProtoService.OwlSearchRequest owlSearchRequest)
        {
            return _itemClient.UseOwlSearch(owlSearchRequest);
        }
        /// <summary>队伍变更：一元拿回结果码；成功时的成员广播由 master 另行推送。</summary>
        public async Task<ProtoService.UpdateTeamResponse> SendUpdateTeam(int teamId, PartyOperation operation, int fromId, int toId, int reason)
        {
            return await _teamClient.UpdateTeamAsync(new ProtoService.UpdateTeamRequest
            {
                FromId = fromId,
                Operation = (int)operation,
                TargetId = toId,
                TeamId = teamId,
                Reason = reason
            });
        }
        public ProtoService.GetTeamResponse GetTeam(int party)
        {
            return _teamClient.GetTeamModel(new ProtoService.GetTeamRequest { Id = party });
        }

        public ProtoService.GetGuildResponse GetGuild(int id)
        {
            return _guildClient.GetGuildModel(new ProtoService.GetGuildRequest { Id = id });
        }

        public async Task CreateGuild(ProtoService.CreateGuildRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.CreateGuild, request);
        }

        public async Task BroadcastGuildMessage(int guildId, int v, string callout)
        {
            await InternalSession.SendAsync(ChannelSendCode.DropGuildMessage, new ProtoService.GuildDropMessageRequest { GuildId = guildId, Type = v, Message = callout });
        }

        public async Task SendUpdateGuildGP(ProtoService.UpdateGuildGPRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateGuildGp, request);
        }

        public async Task SendUpdateGuildRankTitle(ProtoService.UpdateGuildRankTitleRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateGuildRankTitle, request);
        }

        public async Task SendUpdateGuildNotice(ProtoService.UpdateGuildNoticeRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateGuildNotice, request);
        }

        public async Task SendUpdateGuildCapacity(ProtoService.UpdateGuildCapacityRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateGuildCapacity, request);
        }

        public async Task SendUpdateGuildEmblem(ProtoService.UpdateGuildEmblemRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateGuildEmblem, request);
        }

        public async Task SendGuildDisband(ProtoService.GuildDisbandRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.DisbandGuild, request);
        }

        public async Task SendChangePlayerGuildRank(ProtoService.UpdateGuildMemberRankRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.ChangeGuildMemberRank, request);
        }

        public async Task SendGuildExpelMember(ProtoService.ExpelFromGuildRequest expelFromGuildRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.ExpelGuildMember, expelFromGuildRequest);
        }

        public async Task SendPlayerLeaveGuild(ProtoService.LeaveGuildRequest leaveGuildRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.LeaveGuild, leaveGuildRequest);
        }

        public async Task SendPlayerJoinGuild(ProtoService.JoinGuildRequest joinGuildRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.JoinGuild, joinGuildRequest);
        }

        public ProtoService.GetAllianceResponse GetAlliance(int id)
        {
            return _allianceClient.GetAllianceModel(new ProtoService.GetAllianceRequest { Id = id });
        }

        public ProtoService.CreateAllianceCheckResponse CreateAllianceCheck(ProtoService.CreateAllianceCheckRequest request)
        {
            return _allianceClient.CreateAllianceCheck(request);
        }

        public async Task CreateAlliance(ProtoService.CreateAllianceRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.CreateAlliance, request);
        }

        public async Task SendGuildLeaveAlliance(ProtoService.GuildLeaveAllianceRequest guildLeaveAllianceRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.LeaveAlliance, guildLeaveAllianceRequest);
        }

        public async Task SendAllianceExpelGuild(ProtoService.AllianceExpelGuildRequest allianceExpelGuildRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.ExpelAllianceGuild, allianceExpelGuildRequest);
        }

        public async Task SendChangeAllianceLeader(ProtoService.AllianceChangeLeaderRequest allianceChangeLeaderRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateAllianceLeader, allianceChangeLeaderRequest);
        }

        public async Task SendChangePlayerAllianceRank(ProtoService.ChangePlayerAllianceRankRequest changePlayerAllianceRankRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateAllianceGuildRank, changePlayerAllianceRankRequest);
        }

        public async Task SendIncreaseAllianceCapacity(ProtoService.IncreaseAllianceCapacityRequest increaseAllianceCapacityRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateAllianceCapacity, increaseAllianceCapacityRequest);
        }

        public async Task SendUpdateAllianceRankTitle(ProtoService.UpdateAllianceRankTitleRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateAllianceRankTitle, request);
        }

        public async Task SendUpdateAllianceNotice(ProtoService.UpdateAllianceNoticeRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.UpdateAllianceNotice, request);
        }

        public async Task SendAllianceDisband(ProtoService.DisbandAllianceRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.DisbandAlliance, request);
        }

        public async Task AllianceBroadcastPlayerInfo(ProtoService.AllianceBroadcastPlayerInfoRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.AllianceBroadcastPlayerInfo, request);
        }

        /// <summary>加入聊天室：一元拿回结果码与房间快照。</summary>
        public async Task<ProtoService.JoinChatRoomResponse> SendPlayerJoinChatRoom(ProtoService.JoinChatRoomRequest request)
        {
            return await _chatRoomClient.JoinChatRoomAsync(request);
        }

        /// <summary>离开聊天室：一元拿回结果码。</summary>
        public async Task<ProtoService.LeaveChatRoomResponse> SendPlayerLeaveChatRoom(ProtoService.LeaveChatRoomRequest request)
        {
            return await _chatRoomClient.LeaveChatRoomAsync(request);
        }

        public async Task SendChatRoomMesage(ProtoService.SendChatRoomMessageRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.SendChatRoomMessage, request);
        }

        /// <summary>创建聊天室：一元拿回房间 id。</summary>
        public async Task<ProtoService.CreateChatRoomResponse> SendCreateChatRoom(ProtoService.CreateChatRoomRequest request)
        {
            return await _chatRoomClient.CreateChatRoomAsync(request);
        }

        public async Task SendInvitation(ProtoService.CreateInviteRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.SendInvitation, request);
        }

        public async Task AnswerInvitation(ProtoService.AnswerInviteRequest request)
        {
            await InternalSession.SendAsync(ChannelSendCode.AnswerInvitation, request);
        }

        public void RegisterExpedition(ProtoModel.ExpeditionRegistry request)
        {
            _gameClient.RegisterExpedition(request);
        }

        public ProtoService.ExpeditionCheckResponse CanStartExpedition(ProtoService.ExpeditionCheckRequest expeditionCheckRequest)
        {
            return _gameClient.CheckExpedition(expeditionCheckRequest);
        }

        /// <summary>领取新年卡：一元拿回结果码。</summary>
        public async Task<ProtoService.ReceiveNewYearCardResponse> ReceiveNewYearCard(ProtoService.ReceiveNewYearCardRequest request)
        {
            return await _newYearCardClient.ReceiveNewYearCardAsync(request);
        }

        /// <summary>寄新年卡：一元拿回结果码。</summary>
        public async Task<ProtoService.SendNewYearCardResponse> SendNewYearCard(ProtoService.SendNewYearCardRequest request)
        {
            return await _newYearCardClient.SendNewYearCardAsync(request);
        }

        /// <summary>丢弃新年卡：一元拿回更新列表。</summary>
        public async Task<ProtoService.DiscardNewYearCardResponse> SendDiscardNewYearCard(ProtoService.DiscardNewYearCardRequest request)
        {
            return await _newYearCardClient.DiscardNewYearCardAsync(request);
        }

        public async Task<ProtoService.SetFlyResponse> SendSetFly(ProtoService.SetFlyRequest setFlyRequest)
        {
            return await _systemClient.SetAccountFlyAsync(setFlyRequest);
        }

        public async Task SendReloadEvents(ProtoService.ReloadEventsRequest reloadEventsRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.ReloadWorldEvents, reloadEventsRequest);
        }

        public ProtoService.CreateTVMessageResponse BroadcastTV(ProtoService.CreateTVMessageRequest request)
        {
            return _itemClient.UseTVMessage(request);
        }

        public ProtoService.UseItemMegaphoneResponse SendItemMegaphone(ProtoService.UseItemMegaphoneRequest request)
        {
            return _itemClient.UseMegaPhone(request);
        }

        public ProtoModel.DropAllProto RequestDropData()
        {
            return _gameClient.LoadMobDropData(new Empty());
        }

        public ProtoService.QueryMonsterCardDataResponse RequestMonsterCardData()
        {
            return _gameClient.LoadMonsterCardData(new Empty());
        }

        public ProtoService.QueryRankedGuildsResponse RequestRankedGuilds()
        {
            return _guildClient.GetGuildRank(new Empty());
        }

        public ProtoService.GetPLifeByMapIdResponse RequestPLifeByMapId(ProtoService.GetPLifeByMapIdRequest requestPLifeByMapIdRequest)
        {
            return _gameClient.GetLifeByMapId(requestPLifeByMapIdRequest);
        }

        public ProtoService.GetAllPLifeResponse GetAllPLife(ProtoService.GetAllPLifeRequest request)
        {
            return _gameClient.GetAllPLife(request);
        }

        public async Task SendCreatePLife(ProtoService.CreatePLifeRequest createPLifeRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.CreatePLife, createPLifeRequest);
        }

        public async Task SendRemovePLife(ProtoService.RemovePLifeRequest removePLifeRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.RemovePLife, removePLifeRequest);
        }

        public async Task<ProtoService.BuyCashItemResponse> SendBuyCashItem(ProtoService.BuyCashItemRequest buyCashItemRequest)
        {
            return await _cashClient.BuyCashItemAsync(buyCashItemRequest);
        }

        public ProtoService.CashShopStateResponse GetCashShopState(ProtoService.CashShopStateRequest request)
        {
            return _cashClient.GetCashShopState(request);
        }

        public async Task<ProtoService.GainCashResponse> GainCash(ProtoService.GainCashRequest request)
        {
            return await _cashClient.GainCashAsync(request);
        }

        public async Task<ProtoService.TakeCashItemResponse> TakeCashItem(ProtoService.TakeCashItemRequest request)
        {
            return await _cashClient.TakeCashItemAsync(request);
        }

        public async Task<ProtoService.PutCashItemResponse> PutCashItem(ProtoService.PutCashItemRequest request)
        {
            return await _cashClient.PutCashItemAsync(request);
        }

        public async Task<ProtoService.BuyQuestItemResponse> BuyQuestItem(ProtoService.BuyQuestItemRequest request)
        {
            return await _cashClient.BuyQuestItemAsync(request);
        }

        public async Task<ProtoService.AddCashItemsResponse> AddCashItems(ProtoService.AddCashItemsRequest request)
        {
            return await _cashClient.AddCashItemsAsync(request);
        }

        public async Task<ProtoService.UseCashShopSurpriseResponse> UseCashShopSurprise(ProtoService.UseCashShopSurpriseRequest request)
        {
            return await _cashClient.UseCashShopSurpriseAsync(request);
        }

        public async Task<ProtoService.UpdateWishListResponse> UpdateCashWishList(ProtoService.UpdateWishListRequest request)
        {
            return await _cashClient.UpdateWishListAsync(request);
        }

        public async Task<ProtoService.GainSlotResponse> GainInventorySlots(ProtoService.GainInventorySlotsRequest request)
        {
            return await _cashClient.GainInventorySlotsAsync(request);
        }

        public async Task<ProtoService.GainSlotResponse> GainStorageSlots(ProtoService.GainStorageSlotsRequest request)
        {
            return await _cashClient.GainStorageSlotsAsync(request);
        }

        public async Task<ProtoService.GainSlotResponse> GainCharacterSlots(ProtoService.GainCharacterSlotsRequest request)
        {
            return await _cashClient.GainCharacterSlotsAsync(request);
        }

        public ProtoModel.RemoteHiredMerchantProto LoadPlayerHiredMerchant(ProtoService.GetPlayerHiredMerchantRequest getPlayerShopRequest)
        {
            return _gameClient.LoadPlayerHiredMerchant(getPlayerShopRequest);
        }

        public void SyncPlayerShop(ProtoService.SyncPlayerShopRequest request)
        {
            _syncClient.SyncPlayerShop(request);
        }

        public async Task<ProtoService.CommitRetrievedResponse> CommitRetrievedFromFredrick(ProtoService.CommitRetrievedRequest commitRetrievedRequest)
        {
            return await _gameClient.CommitRetrievedFromFredrickAsync(commitRetrievedRequest);
        }

        public async Task BatchSyncPlayerShop(ProtoService.BatchSyncPlayerShopRequest request)
        {
            await _syncClient.BatchSyncPlayerShopAsync(request);
        }

        public ProtoService.StoreItemsResponse SaveItems(ProtoService.StoreItemsRequest request)
        {
            return _itemClient.SaveItems(request);
        }

        public ProtoService.LoadItemsFromStoreResponse LoadItemFromStore(ProtoService.LoadItemsFromStoreRequest loadItemsFromStoreRequest)
        {
            return _itemClient.LoadItemFromStore(loadItemsFromStoreRequest);
        }

        public async Task BatchSyncMap(List<ProtoModel.MapSyncProto> data)
        {
            var req = new ProtoModel.MapBatchSyncProto();
            req.List.AddRange(data);
            await InternalSession.SendAsync(ChannelSendCode.SyncMap, req);
        }

        /// <summary>提交举报：一元拿回结果码。</summary>
        public async Task<ProtoService.SendReportResponse> SendReport(ProtoService.SendReportRequest request)
        {
            return await _reportClient.SendReportAsync(request);
        }

        /// <summary>开关玩家监视：一元拿回结果。</summary>
        public async Task<ProtoService.ToggleMonitorPlayerResponse> SetMonitor(ProtoService.ToggleMonitorPlayerRequest request)
        {
            return await _adminClient.ToggleMonitorAsync(request);
        }

        public ProtoModel.MonitorDataWrapperProto LoadMonitor()
        {
            return _gameClient.LoadMonitor(new Empty());
        }

        /// <summary>开关自动封号忽略：一元拿回结果。</summary>
        public async Task<ProtoService.ToggleAutoBanIgnoreResponse> SetAutoBanIgnored(ProtoService.ToggleAutoBanIgnoreRequest request)
        {
            return await _adminClient.ToggleAutoBanIgnoreAsync(request);
        }

        public ProtoModel.AutoBanIgnoredWrapperProto LoadAutobanIgnoreData()
        {
            return _systemClient.GetAutobanIgnores(new Empty());
        }

        public async Task AntiMacroNotify(ProtoModel.AntiMacroNotifyMessageProto message)
        {
            await InternalSession.SendAsync(ChannelSendCode.AntiMacroNotify, message);
        }

        /// <summary>封号：一元拿回结果码。</summary>
        public async Task<ProtoService.BanResponse> Ban(ProtoService.BanRequest request)
        {
            return await _adminClient.BanAsync(request);
        }

        /// <summary>解封：一元拿回结果码。</summary>
        public async Task<ProtoService.UnbanResponse> Unban(ProtoService.UnbanRequest request)
        {
            return await _adminClient.UnbanAsync(request);
        }

        /// <summary>设置 GM 等级：一元拿回结果码。</summary>
        public async Task<ProtoService.SetGmLevelResponse> SetGmLevel(ProtoService.SetGmLevelRequest request)
        {
            return await _adminClient.SetGmLevelAsync(request);
        }

        public ProtoService.ShowOnlinePlayerResponse GetOnlinedPlayers()
        {
            return _systemClient.GetOnlinedPlayers(new Empty());
        }

        /// <summary>把目标玩家传送到操作者所在频道：一元拿回结果与目标频道号。</summary>
        public async Task<ProtoService.WrapPlayerByNameResponse> WarpPlayerByName(ProtoService.WrapPlayerByNameRequest request)
        {
            return await _adminClient.WarpPlayerAsync(request);
        }

        /// <summary>召唤目标玩家：一元拿回结果。</summary>
        public async Task<ProtoService.SummonPlayerByNameResponse> SummonPlayerByName(ProtoService.SummonPlayerByNameRequest request)
        {
            return await _adminClient.SummonPlayerAsync(request);
        }

        /// <summary>断开目标玩家：一元拿回结果码。</summary>
        public async Task<ProtoService.DisconnectPlayerByNameResponse> DisconnectPlayerByName(ProtoService.DisconnectPlayerByNameRequest request)
        {
            return await _adminClient.DisconnectPlayerAsync(request);
        }

        public ProtoModel.GetAllClientInfo GetOnliendClientInfo()
        {
            return _systemClient.GetOnlinedClients(new Empty());
        }

        public async Task ShutdownMaster(ProtoService.ShutdownMasterRequest shutdownMasterRequest)
        {
            await _systemClient.ShutdownMasterAsync(shutdownMasterRequest);
        }

        public ProtoModel.ServerStateProto GetServerState()
        {
            return _systemClient.GetServerState(new Empty());
        }

        public ProtoModel.GacheponDataProto GetGachaponData()
        {
            return _gameClient.LoadGachaponData(new Empty());
        }

        public async Task<ProtoService.NameChangeResponse> ReigsterNameChange(ProtoService.NameChangeRequest nameChangeRequest)
        {
            return await _gameClient.ChangeNameAsync(nameChangeRequest);
        }

        public async Task BatchSyncPlayer(List<ProtoModel.PlayerSaveProto> data, bool saveDB = false)
        {
            var req = new ProtoService.BatchSyncPlayerRequest() { SaveDb = saveDB };
            req.List.AddRange(data);
            await _syncClient.BatchSyncPlayerAsync(req);
        }


        /// <summary>
        /// 角色快照同步。
        /// <para>
        /// 必须和 <see cref="UpdateAccountState"/> 用同一种传输，而且必须是「等对端处理完」的语义：
        /// 登出时先同步快照、再置账号下线，两步都是一元完整往返，master 侧又都进同一个命令循环，
        /// 顺序才是确定的。这条以前走双向流，和 gRPC 的登出请求分属两条连接，
        /// 于是迟到快照会把已下线角色写回在线。
        /// </para>
        /// </summary>
        public async Task SyncPlayer(ProtoModel.PlayerSaveProto data, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown, bool saveDB = false)
        {
            await _syncClient.SyncPlayerAsync(new ProtoService.SyncPlayerRequest { Trigger = (int)trigger, Data = data, SaveDb = saveDB });
        }
        /// <summary>按名字加好友：一元拿回结果（含 Buddy 数据）。</summary>
        public async Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyRequest request)
        {
            return await _buddyClient.AddBuddyAsync(request);
        }

        /// <summary>按 id 加好友：一元。</summary>
        public async Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyByIdRequest request)
        {
            return await _buddyClient.AddBuddyByIdAsync(request);
        }

        public async Task SendBuddyMessage(ProtoModel.SendBuddyNoticeMessageProto request)
        {
            await InternalSession.SendAsync(ChannelSendCode.DropBuddyMessage, request);
        }

        /// <summary>删除好友：一元拿回结果码。</summary>
        public async Task<ProtoService.DeleteBuddyResponse> SendDeleteBuddy(ProtoService.DeleteBuddyRequest deleteBuddyRequest)
        {
            return await _buddyClient.DeleteBuddyAsync(deleteBuddyRequest);
        }

        public async Task SendWhisper(ProtoService.SendWhisperMessageRequest sendWhisperMessageRequest)
        {
            await InternalSession.SendAsync(ChannelSendCode.SendWhisper, sendWhisperMessageRequest);
        }

        /// <summary>查询玩家位置：纯查询，一元直接返回；旧实现靠流推送 OnBuddyLocation。</summary>
        public async Task<ProtoService.GetLocationResponse> GetLocation(ProtoService.GetLocationRequest getLocationRequest)
        {
            return await _buddyClient.GetLocationAsync(getLocationRequest);
        }

        public async Task<ProtoService.UseCdkResponse> UseCdk(ProtoService.UseCdkRequest useCdkRequest)
        {
            return await _gameClient.UseCDKAsync(useCdkRequest);
        }

        public void HealthCheck(ProtoModel.MonitorData data)
        {
            _systemClient.HealthCheck(data);
        }

        public async Task<bool> GainCharacterSlot(int accountId)
        {
            var res = await _systemClient.GainCharacterSlotAsync(new ProtoService.GainAccountCharacterSlotRequest { AccId = accountId });
            return res.Code == 0;
        }

        public async Task SendGuildPacket(ProtoService.GuildPacketRequest guildPacketRequest)
        {
            await _guildClient.SendGuildPacketAsync(guildPacketRequest);
        }

        public async Task SendMultiChatAsync(int type, string fromName, string msg, int[] receivers)
        {
            var data = new ProtoModel.MultiChatMessage { Type = type, FromName = fromName, Text = msg };
            data.Receivers.AddRange(receivers);
            await InternalSession.SendAsync(ChannelSendCode.MultiChat, data);
        }

        public async Task SaveAllNotifyAsync()
        {
            await InternalSession.SendAsync(ChannelSendCode.SaveAll);
        }

        public async Task DisconnectAllNotifyAsync()
        {
            await InternalSession.SendAsync(ChannelSendCode.DisconnectAll);
        }

        #region Duey
        public async Task<ProtoService.CreatePackageResponse> CreateDueyPackage(ProtoService.CreatePackageRequest request)
        {
            return await _dueyClient.CreateDueyPackageAsync(request);
        }

        /// <summary>领取包裹：一元拿回校验结果（含加锁的包数据），发货在频道侧完成。</summary>
        public async Task<ProtoService.TakeDueyPackageResponse> TakeDueyPackage(ProtoService.TakeDueyPackageRequest request)
        {
            return await _dueyClient.TakeDueyPackageAsync(request);
        }

        /// <summary>移除包裹：一元拿回结果码。</summary>
        public async Task<ProtoService.RemovePackageResponse> RequestRemovePackage(ProtoService.RemovePackageRequest request)
        {
            return await _dueyClient.RemovePackageAsync(request);
        }

        /// <summary>
        /// 一元调用直接拿回包裹列表。
        /// 旧实现只发一个 <c>LoadDueyPackage</c> 消息，真正的数据由 master 通过双向流推回频道，
        /// 等于一次「请求 + 推送」两跳；改成一元后是一次完整往返，结果就在这里返回。
        /// </summary>
        public async Task<ProtoService.GetPlayerDueyPackageResponse> GetDueyPackagesByPlayerId(ProtoService.GetPlayerDueyPackageRequest request)
        {
            return await _dueyClient.GetPlayerDueyPackageAsync(request);
        }

        /// <summary>汇报发货结果：一元 + await，确保 master 侧真正删包后才继续。</summary>
        public async Task TakeDueyPackageCommit(ProtoService.TakeDueyPackageCommitRequest takeDueyPackageCommit)
        {
            await _dueyClient.TakeDueyPackageCommitAsync(takeDueyPackageCommit);
        }

        #endregion

        #region MTS
        public async Task<ProtoService.ChangePageResponse> ChangeMTSPage(ProtoService.ChangePageRequest request)
        {
            return await _mtsClient.ChangePageAsync(request);
        }

        public async Task<ProtoService.SaleItemResponse> SaleMTSItem(ProtoService.SaleItemRequest request)
        {
            return await _mtsClient.SaleItemAsync(request);
        }

        public async Task<ProtoService.CancelSaleItemResponse> CancelMTSSale(ProtoService.CancelSaleItemRequest request)
        {
            return await _mtsClient.CancelSaleItemAsync(request);
        }

        public async Task<ProtoService.AddItemToCartResponse> AddMTSCartItem(ProtoService.AddItemToCartRequest request)
        {
            return await _mtsClient.AddItemToCartAsync(request);
        }

        public async Task<ProtoService.RemoveItemFromCartResponse> RemoveMTSCartItem(ProtoService.RemoveItemFromCartRequest request)
        {
            return await _mtsClient.RemoveItemFromCartAsync(request);
        }

        public async Task<ProtoService.TakeItemResponse> TakeMTSItem(ProtoService.TakeItemRequest request)
        {
            return await _mtsClient.TakeItemAsync(request);
        }

        public async Task<ProtoService.BuyResponse> BuyMTSItem(ProtoService.BuyRequest request)
        {
            return await _mtsClient.BuyAsync(request);
        }

        public async Task<ProtoService.MTSOperationResponse> RegisterMTSWanted(ProtoService.WantedRequest request)
        {
            return await _mtsClient.RegisterWantedAsync(request);
        }

        public async Task<ProtoService.MTSOperationResponse> CancelMTSWanted(ProtoService.ProductRequest request)
        {
            return await _mtsClient.CancelWantedAsync(request);
        }

        public async Task<ProtoService.MTSOperationResponse> FulfillMTSWanted(ProtoService.FulfillWantedRequest request)
        {
            return await _mtsClient.FulfillWantedAsync(request);
        }

        public async Task<ProtoService.MTSOperationResponse> LoadMTSWanted(ProtoService.ProductRequest request)
        {
            return await _mtsClient.LoadWantedAsync(request);
        }

        public async Task<ProtoService.SaleItemResponse> RegisterMTSAuction(ProtoService.SaleItemRequest request)
        {
            return await _mtsClient.RegisterAuctionAsync(request);
        }

        public async Task<ProtoService.MTSOperationResponse> BidMTSAuction(ProtoService.BidRequest request)
        {
            return await _mtsClient.BidAuctionAsync(request);
        }
        #endregion


        /// <summary>关监狱：一元拿回结果。</summary>
        public async Task<ProtoService.CreateJailResponse> JailPlayer(ProtoService.CreateJailRequest request)
        {
            return await _jailClient.JailAsync(request);
        }

        /// <summary>解除监狱：一元拿回结果。</summary>
        public async Task<ProtoService.CreateUnjailResponse> UnjailPlayer(ProtoService.CreateUnjailRequest request)
        {
            return await _jailClient.UnjailAsync(request);
        }

        public async Task SendRemoveDoor(int ownerId)
        {
            await InternalSession.SendAsync(ChannelSendCode.RemoveDoor);
        }

        public async Task<ProtoModel.GetRewardsResponse> GetActiveRewards(ProtoModel.GetRewardsRequest request)
        {
            return await _gameClient.GetActiveRewardsAsync(request);
        }

        public async Task<ProtoService.UseCdkResponse> TakeReward(ProtoService.UseIdRequest request)
        {
            return await _gameClient.TakeRewardAsync(request);
        }
    }
}
