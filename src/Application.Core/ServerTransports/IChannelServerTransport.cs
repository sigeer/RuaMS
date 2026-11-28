using Application.Shared.Events;
using Application.Shared.Login;
using Application.Shared.Servers;
using Application.Shared.Team;
using Google.Protobuf;
using System.Net;

namespace Application.Core.ServerTransports
{
    /// <summary>
    /// 请求MasterServer
    /// </summary>
    public interface IChannelServerTransport : IServerTransport
    {
        Task SendAsync(int type, CancellationToken cancellationToken = default);
        Task SendAsync(int type, IMessage message, CancellationToken cancellationToken = default);
        public long GetCurrentTime();
        public int GetCurrentTimestamp();

        Task RegisterServer(List<ChannelConfig> channels, CancellationToken cancellationToken = default);
        void HealthCheck(ProtoModel.MonitorData data);
        Task DropWorldMessage(ProtoService.DropMessageRequest request);
        /// <summary>
        /// 向全服发送数据包
        /// </summary>
        /// <param name="p"></param>
        Task BroadcastMessage(ProtoService.PacketRequest p);

        #region
        void RemoveGuildQueued(int guildId);
        bool IsGuildQueued(int guildId);
        void PutGuildQueued(int guildId);
        #endregion

        /// <summary>
        /// 更新全局倍率设置
        /// </summary>
        /// <param name="updatePatch"></param>
        Task SendWorldConfig(ProtoModel.WorldConfig updatePatch);

        #region Team
        /// <summary>建队：一元拿回结果（含队伍 DTO），旧实现靠流推回。</summary>
        Task<ProtoService.CreateTeamResponse> CreateTeam(ProtoService.CreateTeamRequest request);
        #endregion

        #region
        Task SendTimer(int seconds);
        Task RemoveTimer();
        #endregion



        #region Guild

        #endregion

        #region login
        IPEndPoint GetChannelEndPoint(int channel);
        Task<AccountLoginStatus> UpdateAccountState(int accId, sbyte state);
        void SetCharacteridInTransition(string v, int cid);
        bool HasCharacteridInTransition(string clientSession);
        ProtoModel.PlayerGetterProto? GetPlayerData(string clientSession, int cid);
        bool CheckCharacterName(string name);
        void SendBuffObject(int v, ProtoModel.PlayerBuffProto playerBuffSaveDto);
        ProtoModel.PlayerBuffProto GetBuffObject(int id);
        /// <summary>
        /// 设置玩家在线
        /// </summary>
        /// <param name="id">玩家id</param>
        /// <param name="channelId">频道号</param>
        Task SetPlayerOnlined(int id, int channelId);
        ProtoModel.DropAllProto RequestAllReactorDrops();
        int[] RequestReactorSkillBooks();
        ProtoModel.SpecialCashItemListProto RequestSpecialCashItems();

        ProtoService.GetMyGiftsResponse LoadPlayerGifts(ProtoService.GetMyGiftsRequest request);
        void ClearGifts(int[] giftIdArray);
        Task<bool> SendNormalNoteMessage(int senderId, string toName, string noteMessage);
        ProtoModel.NoteProto? DeleteNoteMessage(int id);
        ProtoModel.ShopProto? GetShop(int id, bool isShopId);
        ProtoService.LoadCharacterRankResponse LoadPlayerRanking(int topCount);
        int[][] GetMostSellerCashItems();
        ProtoService.OwlSearchResponse SendOwlSearch(ProtoService.OwlSearchRequest owlSearchRequest);
        ProtoService.OwlSearchRecordResponse GetOwlSearchedItems();
        /// <summary>队伍变更：一元拿回结果码；成功时成员广播由 master 另推。</summary>
        Task<ProtoService.UpdateTeamResponse> SendUpdateTeam(int teamId, PartyOperation operation, int fromId, int toId, int reason);
        ProtoService.GetTeamResponse GetTeam(int party);

        ProtoService.GetGuildResponse GetGuild(int id);
        Task CreateGuild(ProtoService.CreateGuildRequest request);
        Task BroadcastGuildMessage(int guildId, int v, string callout);
        Task SendUpdateGuildGP(ProtoService.UpdateGuildGPRequest request);
        Task SendUpdateGuildRankTitle(ProtoService.UpdateGuildRankTitleRequest request);
        Task SendUpdateGuildNotice(ProtoService.UpdateGuildNoticeRequest request);
        Task SendUpdateGuildCapacity(ProtoService.UpdateGuildCapacityRequest request);
        Task SendUpdateGuildEmblem(ProtoService.UpdateGuildEmblemRequest request);
        Task SendGuildDisband(ProtoService.GuildDisbandRequest request);
        Task SendChangePlayerGuildRank(ProtoService.UpdateGuildMemberRankRequest request);
        Task SendGuildExpelMember(ProtoService.ExpelFromGuildRequest expelFromGuildRequest);
        Task SendPlayerLeaveGuild(ProtoService.LeaveGuildRequest leaveGuildRequest);
        Task SendPlayerJoinGuild(ProtoService.JoinGuildRequest joinGuildRequest);


        ProtoService.GetAllianceResponse GetAlliance(int id);
        ProtoService.CreateAllianceCheckResponse CreateAllianceCheck(ProtoService.CreateAllianceCheckRequest request);
        Task CreateAlliance(ProtoService.CreateAllianceRequest request);
        Task SendGuildLeaveAlliance(ProtoService.GuildLeaveAllianceRequest guildLeaveAllianceRequest);
        Task SendAllianceExpelGuild(ProtoService.AllianceExpelGuildRequest allianceExpelGuildRequest);
        Task SendChangeAllianceLeader(ProtoService.AllianceChangeLeaderRequest allianceChangeLeaderRequest);
        Task SendChangePlayerAllianceRank(ProtoService.ChangePlayerAllianceRankRequest changePlayerAllianceRankRequest);
        Task SendIncreaseAllianceCapacity(ProtoService.IncreaseAllianceCapacityRequest increaseAllianceCapacityRequest);
        Task SendUpdateAllianceRankTitle(ProtoService.UpdateAllianceRankTitleRequest request);
        Task SendUpdateAllianceNotice(ProtoService.UpdateAllianceNoticeRequest updateAllianceNoticeRequest);
        Task SendAllianceDisband(ProtoService.DisbandAllianceRequest disbandAllianceRequest);
        Task AllianceBroadcastPlayerInfo(ProtoService.AllianceBroadcastPlayerInfoRequest request);
        #endregion

        /// <summary>加入聊天室：一元拿回结果码与房间快照；成员通知由 master 推送。</summary>
        Task<ProtoService.JoinChatRoomResponse> SendPlayerJoinChatRoom(ProtoService.JoinChatRoomRequest joinChatRoomRequest);

        /// <summary>离开聊天室：一元拿回结果码；剩余成员通知由 master 推送。</summary>
        Task<ProtoService.LeaveChatRoomResponse> SendPlayerLeaveChatRoom(ProtoService.LeaveChatRoomRequest leaveChatRoomRequst);

        Task SendChatRoomMesage(ProtoService.SendChatRoomMessageRequest sendChatRoomMessageRequest);

        /// <summary>创建聊天室：一元拿回房间 id。</summary>
        Task<ProtoService.CreateChatRoomResponse> SendCreateChatRoom(ProtoService.CreateChatRoomRequest createChatRoomRequest);

        Task SendInvitation(ProtoService.CreateInviteRequest request);
        Task AnswerInvitation(ProtoService.AnswerInviteRequest request);

        void RegisterExpedition(ProtoModel.ExpeditionRegistry request);
        ProtoService.ExpeditionCheckResponse CanStartExpedition(ProtoService.ExpeditionCheckRequest expeditionCheckRequest);

        /// <summary>领取新年卡：一元拿回结果码；寄件人通知仍由 master 推送。</summary>
        Task<ProtoService.ReceiveNewYearCardResponse> ReceiveNewYearCard(ProtoService.ReceiveNewYearCardRequest receiveNewYearCardRequest);

        /// <summary>寄新年卡：一元拿回结果码；收件人通知仍由 master 推送。</summary>
        Task<ProtoService.SendNewYearCardResponse> SendNewYearCard(ProtoService.SendNewYearCardRequest sendNewYearCardRequest);

        /// <summary>丢弃新年卡：一元拿回需要从界面移除的列表。</summary>
        Task<ProtoService.DiscardNewYearCardResponse> SendDiscardNewYearCard(ProtoService.DiscardNewYearCardRequest discardNewYearCardRequest);

        Task<ProtoService.SetFlyResponse> SendSetFly(ProtoService.SetFlyRequest setFlyRequest);
        Task SendReloadEvents(ProtoService.ReloadEventsRequest reloadEventsRequest);
        ProtoService.CreateTVMessageResponse BroadcastTV(ProtoService.CreateTVMessageRequest request);
        ProtoService.UseItemMegaphoneResponse SendItemMegaphone(ProtoService.UseItemMegaphoneRequest request);
        ProtoModel.DropAllProto RequestDropData();
        ProtoService.QueryMonsterCardDataResponse RequestMonsterCardData();
        ProtoService.QueryRankedGuildsResponse RequestRankedGuilds();
        ProtoService.GetAllPLifeResponse GetAllPLife(ProtoService.GetAllPLifeRequest request);
        ProtoService.GetPLifeByMapIdResponse RequestPLifeByMapId(ProtoService.GetPLifeByMapIdRequest requestPLifeByMapIdRequest);
        Task SendCreatePLife(ProtoService.CreatePLifeRequest createPLifeRequest);
        Task SendRemovePLife(ProtoService.RemovePLifeRequest removePLifeRequest);
        Task<ProtoService.BuyCashItemResponse> SendBuyCashItem(ProtoService.BuyCashItemRequest buyCashItemRequest);

        /// <summary>
        /// 商城的全部状态（余额、现金仓、格数、愿望单）：频道不缓存，按需查询
        /// </summary>
        ProtoService.CashShopStateResponse GetCashShopState(ProtoService.CashShopStateRequest request);

        /// <summary>
        /// 增减点数（拾取、Duey、礼包、GM 命令）
        /// </summary>
        Task<ProtoService.GainCashResponse> GainCash(ProtoService.GainCashRequest request);

        #region 现金商城
        /// <summary>现金仓 → 背包（op 0x0D）</summary>
        Task<ProtoService.TakeCashItemResponse> TakeCashItem(ProtoService.TakeCashItemRequest request);
        /// <summary>背包 → 现金仓（op 0x0E）</summary>
        Task<ProtoService.PutCashItemResponse> PutCashItem(ProtoService.PutCashItemRequest request);
        /// <summary>金币购买商城任务物品（op 0x20）：扣金币、落背包都在中心服</summary>
        Task<ProtoService.BuyQuestItemResponse> BuyQuestItem(ProtoService.BuyQuestItemRequest request);
        /// <summary>把频道生成好的物品落进中心服（现金仓或背包）</summary>
        Task<ProtoService.AddCashItemsResponse> AddCashItems(ProtoService.AddCashItemsRequest request);
        /// <summary>用频道这份现金仓整份覆盖中心服的</summary>
        Task<ProtoService.UseCashShopSurpriseResponse> UseCashShopSurprise(ProtoService.UseCashShopSurpriseRequest request);
        /// <summary>愿望单（op 0x05）</summary>
        Task<ProtoService.UpdateWishListResponse> UpdateCashWishList(ProtoService.UpdateWishListRequest request);
        /// <summary>背包扩容（op 0x06）</summary>
        Task<ProtoService.GainSlotResponse> GainInventorySlots(ProtoService.GainInventorySlotsRequest request);
        /// <summary>仓库扩容（op 0x07）</summary>
        Task<ProtoService.GainSlotResponse> GainStorageSlots(ProtoService.GainStorageSlotsRequest request);
        /// <summary>角色栏位扩容（op 0x08）</summary>
        Task<ProtoService.GainSlotResponse> GainCharacterSlots(ProtoService.GainCharacterSlotsRequest request);
        #endregion

        ProtoModel.RemoteHiredMerchantProto LoadPlayerHiredMerchant(ProtoService.GetPlayerHiredMerchantRequest getPlayerShopRequest);
        void SyncPlayerShop(ProtoService.SyncPlayerShopRequest request);
        Task<ProtoService.CommitRetrievedResponse> CommitRetrievedFromFredrick(ProtoService.CommitRetrievedRequest commitRetrievedRequest);
        Task BatchSyncPlayerShop(ProtoService.BatchSyncPlayerShopRequest request);

        Task BatchSyncMap(List<ProtoModel.MapSyncProto> data);
        /// <summary>提交举报：一元拿回结果码。</summary>
        Task<ProtoService.SendReportResponse> SendReport(ProtoService.SendReportRequest sendReportRequest);
        /// <summary>开关玩家监视：一元拿回结果。</summary>
        Task<ProtoService.ToggleMonitorPlayerResponse> SetMonitor(ProtoService.ToggleMonitorPlayerRequest toggleMonitorPlayerRequest);
        ProtoModel.MonitorDataWrapperProto LoadMonitor();
        /// <summary>开关自动封号忽略：一元拿回结果。</summary>
        Task<ProtoService.ToggleAutoBanIgnoreResponse> SetAutoBanIgnored(ProtoService.ToggleAutoBanIgnoreRequest toggleAutoBanIgnoreRequest);
        ProtoModel.AutoBanIgnoredWrapperProto LoadAutobanIgnoreData();

        Task AntiMacroNotify(ProtoModel.AntiMacroNotifyMessageProto message);
        /// <summary>封号：一元拿回结果码；被处理的目标玩家仍由 master 推送。</summary>
        Task<ProtoService.BanResponse> Ban(ProtoService.BanRequest banRequest);

        /// <summary>解封：一元拿回结果码。</summary>
        Task<ProtoService.UnbanResponse> Unban(ProtoService.UnbanRequest unbanRequest);

        /// <summary>设置 GM 等级：一元拿回结果码；目标玩家的通知仍由 master 推送。</summary>
        Task<ProtoService.SetGmLevelResponse> SetGmLevel(ProtoService.SetGmLevelRequest setGmLevelRequest);
        ProtoService.ShowOnlinePlayerResponse GetOnlinedPlayers();
        /// <summary>把目标玩家传送到操作者所在频道：一元拿回结果与目标频道号。</summary>
        Task<ProtoService.WrapPlayerByNameResponse> WarpPlayerByName(ProtoService.WrapPlayerByNameRequest wrapPlayerByNameRequest);

        /// <summary>召唤目标玩家：一元拿回结果；被召唤者的传送由 master 推送。</summary>
        Task<ProtoService.SummonPlayerByNameResponse> SummonPlayerByName(ProtoService.SummonPlayerByNameRequest summonPlayerByNameRequest);
        /// <summary>断开目标玩家：一元拿回结果；目标玩家的断线由 master 推送。</summary>
        Task<ProtoService.DisconnectPlayerByNameResponse> DisconnectPlayerByName(ProtoService.DisconnectPlayerByNameRequest disconnectPlayerByNameRequest);
        ProtoModel.GetAllClientInfo GetOnliendClientInfo();
        Task ShutdownMaster(ProtoService.ShutdownMasterRequest shutdownMasterRequest);
        Task CompleteChannelShutdown();
        ProtoModel.ServerStateProto GetServerState();

        ProtoModel.GacheponDataProto GetGachaponData();
        Task<ProtoService.NameChangeResponse> ReigsterNameChange(ProtoService.NameChangeRequest nameChangeRequest);
        Task SyncPlayer(ProtoModel.PlayerSaveProto data, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown, bool saveDB = false);
        Task BatchSyncPlayer(List<ProtoModel.PlayerSaveProto> data, bool saveDB = false);
        #region Buddy
        /// <summary>按名字加好友：一元拿回结果（含 Buddy 数据），旧实现靠流推回。</summary>
        Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyRequest request);

        /// <summary>按 id 加好友：一元。</summary>
        Task<ProtoService.AddBuddyResponse> SendAddBuddyRequest(ProtoService.AddBuddyByIdRequest request);

        Task SendBuddyMessage(ProtoModel.SendBuddyNoticeMessageProto request);

        /// <summary>删除好友：一元拿回结果码。</summary>
        Task<ProtoService.DeleteBuddyResponse> SendDeleteBuddy(ProtoService.DeleteBuddyRequest deleteBuddyRequest);

        /// <summary>查询玩家位置：纯查询，一元直接返回。</summary>
        Task<ProtoService.GetLocationResponse> GetLocation(ProtoService.GetLocationRequest getLocationRequest);
        #endregion

        Task SendWhisper(ProtoService.SendWhisperMessageRequest sendWhisperMessageRequest);


        Task<ProtoService.UseCdkResponse> UseCdk(ProtoService.UseCdkRequest useCdkRequest);
        Task<bool> GainCharacterSlot(int accountId);
        Task SendGuildPacket(ProtoService.GuildPacketRequest guildPacketRequest);
        Task SendMultiChatAsync(int type, string fromName, string msg, int[] receivers);
        Task SaveAllNotifyAsync();
        Task DisconnectAllNotifyAsync();

        #region Duey
        Task<ProtoService.CreatePackageResponse> CreateDueyPackage(ProtoService.CreatePackageRequest request);

        /// <summary>领取包裹：一元拿回校验结果，发货在频道侧完成。</summary>
        Task<ProtoService.TakeDueyPackageResponse> TakeDueyPackage(ProtoService.TakeDueyPackageRequest request);

        /// <summary>移除包裹：一元拿回结果码。</summary>
        Task<ProtoService.RemovePackageResponse> RequestRemovePackage(ProtoService.RemovePackageRequest request);

        /// <summary>
        /// 拉取玩家包裹列表。<b>一元调用，直接返回结果</b>；
        /// 旧实现是发消息给 master 再由流推回来，调用方拿不到返回值。
        /// </summary>
        Task<ProtoService.GetPlayerDueyPackageResponse> GetDueyPackagesByPlayerId(ProtoService.GetPlayerDueyPackageRequest request);

        /// <summary>汇报发货结果。写操作，必须 await 保证 master 侧真正删包。</summary>
        Task TakeDueyPackageCommit(ProtoService.TakeDueyPackageCommitRequest takeDueyPackageCommit);
        #endregion

        #region MTS
        Task<ProtoService.ChangePageResponse> ChangeMTSPage(ProtoService.ChangePageRequest request);
        Task<ProtoService.SaleItemResponse> SaleMTSItem(ProtoService.SaleItemRequest request);
        Task<ProtoService.CancelSaleItemResponse> CancelMTSSale(ProtoService.CancelSaleItemRequest request);
        Task<ProtoService.AddItemToCartResponse> AddMTSCartItem(ProtoService.AddItemToCartRequest request);
        Task<ProtoService.RemoveItemFromCartResponse> RemoveMTSCartItem(ProtoService.RemoveItemFromCartRequest request);
        Task<ProtoService.TakeItemResponse> TakeMTSItem(ProtoService.TakeItemRequest request);
        Task<ProtoService.BuyResponse> BuyMTSItem(ProtoService.BuyRequest request);
        Task<ProtoService.MTSOperationResponse> RegisterMTSWanted(ProtoService.WantedRequest request);
        Task<ProtoService.MTSOperationResponse> CancelMTSWanted(ProtoService.ProductRequest request);
        Task<ProtoService.MTSOperationResponse> FulfillMTSWanted(ProtoService.FulfillWantedRequest request);
        Task<ProtoService.MTSOperationResponse> LoadMTSWanted(ProtoService.ProductRequest request);
        Task<ProtoService.SaleItemResponse> RegisterMTSAuction(ProtoService.SaleItemRequest request);
        Task<ProtoService.MTSOperationResponse> BidMTSAuction(ProtoService.BidRequest request);
        #endregion

        /// <summary>关监狱：一元拿回结果；被关押者的时间更新由 master 推送。</summary>
        Task<ProtoService.CreateJailResponse> JailPlayer(ProtoService.CreateJailRequest request);

        /// <summary>解除监狱：一元拿回结果；被释放者的通知由 master 推送。</summary>
        Task<ProtoService.CreateUnjailResponse> UnjailPlayer(ProtoService.CreateUnjailRequest request);

        Task SendRemoveDoor(int ownerId);
        Task<ProtoModel.GetRewardsResponse> GetActiveRewards(ProtoModel.GetRewardsRequest request);
        Task<ProtoService.UseCdkResponse> TakeReward(ProtoService.UseIdRequest request);
    }
}
