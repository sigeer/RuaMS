using Application.Core.Login.Commands;
using Application.Core.Login.Dtos.Character;
using Application.Core.Login.Dtos.Item;
using Application.Core.Login.Models;
using Application.Core.Login.ServerData;
using Application.Core.Login.Shared;
using Application.EF;
using Application.EF.Entities;
using Application.Shared.Constants;
using Application.Shared.Events;
using Application.Shared.Items;
using Application.Shared.Login;
using Application.Shared.Message;
using Application.Utility;
using Application.Utility.Configs;
using Application.Utility.Exceptions;
using Application.Utility.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Serilog;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ZLinq;

namespace Application.Core.Login.Datas
{
    /// <summary>
    /// 不包含Account，Account可能会在登录时被单独修改
    /// </summary>
    public class CharacterManager : DataStorageBase<int, CharacterLiveObject, CharacterEntity>, IDisposable
    {
        ConcurrentDictionary<string, StoreUnit<CharacterLiveObject>> _nameDataSource = new();


        readonly MasterServer _masterServer;

        public CharacterManager(IMapper mapper, ILogger<CharacterManager> logger, IDbContextFactory<DBContext> dbContextFactory, MasterServer masterServer)
            : base(StorageCategory.Character, dbContextFactory, mapper, logger)
        {
            _masterServer = masterServer;
        }

        protected override int GetKey(CharacterLiveObject model) => model.Character.Id;

        CharacterLiveObject _sysChr = new CharacterLiveObject(new ProtoModel.CharacterProto { Id = ServerConstants.SystemCId, Name = "系统" });
        public CharacterLiveObject? FindPlayerById(int id)
        {
            if (id == ServerConstants.SystemCId)
                return _sysChr;

            if (id <= 0)
                return null;

            return Find(id);
        }


        public CharacterLiveObject? FindPlayerByName(string name)
        {
            if (_nameDataSource.TryGetValue(name, out var data))
            {
                if (data.Flag != StoreFlag.Remove)
                    return data.Data;
                else
                    return null;
            }

            using var dbContext = _dbContextFactory.CreateDbContext();

            var dbData = dbContext.Set<CharacterEntity>().Where(x => x.Name.Equals(name)).FirstOrDefault();
            if (dbData != null)
            {
                var localData = MapModel(dbData);
                SetCache(localData);
                return localData;
            }

            return null;
        }

        public void SetState(CharacterLiveObject obj)
        {
            SetDirty(obj);
        }

        protected override void SetDirty(CharacterLiveObject model)
        {
            base.SetDirty(model);
            SetNameIndex(model, StoreFlag.AddOrUpdate);
        }

        protected override void SetCache(CharacterLiveObject model)
        {
            base.SetCache(model);
            SetNameIndex(model, StoreFlag.Cached);
        }

        protected override void SetRemoved(CharacterLiveObject model)
        {
            base.SetRemoved(model);
            SetNameIndex(model, StoreFlag.Remove);
        }

        /// <summary>
        /// 维护「角色名 → 角色」索引。
        /// <para>
        /// 快照同步每次都走这里，但绝大多数情况索引项已经指向同一个 <see cref="CharacterLiveObject"/>、
        /// 标记也没变（改的只是它内部的 <c>Character</c> 内容）。原来每次都 <c>new StoreUnit</c>，
        /// 等于每条快照一次堆分配 + 三次加锁；这里只做一次快照比对，没变化就直接返回。
        /// </para>
        /// </summary>
        private void SetNameIndex(CharacterLiveObject model, StoreFlag flag)
        {
            var name = model.Character.Name;
            if (!_nameDataSource.TryGetValue(name, out var unit))
            {
                _nameDataSource[name] = new StoreUnit<CharacterLiveObject>(flag, model);
                return;
            }

            var (data, currentFlag, _) = unit.Snapshot();
            if (ReferenceEquals(data, model) && currentFlag == flag)
                return;

            unit.Set(model, flag);
        }

        public List<ProtoModel.CharacterProto> GetAllCachedPlayers()
        {
            return QueryLocal().Select(x => x.Character).ToList();
        }

        protected override CharacterLiveObject MapModel(CharacterEntity entity)
        {
            return new CharacterLiveObject(_mapper.Map<ProtoModel.CharacterProto>(entity));
        }

        protected override CharacterEntity MapEntity(CharacterLiveObject localModel)
        {
            return _mapper.Map<CharacterEntity>(localModel.Character);
        }

        protected override CharacterEntity MapExsitedEntity(CharacterLiveObject localModel, CharacterEntity dbModel)
        {
            return _mapper.Map(localModel.Character, dbModel);
        }

        public string GetPlayerName(int id)
        {
            return FindPlayerById(id)?.Character?.Name ?? StringConstants.CharacterUnknown;
        }

        async Task Update(ProtoModel.PlayerSaveProto obj, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown)
        {
            var origin = FindPlayerById(obj.Character.Id);
            if (origin != null)
            {
                // 已登出的角色不能被一条迟到的快照写回在线：
                // 上线只允许走 CompleteLogin，否则登出会和旧同步/批刷新互相覆盖。
                if (IsStaleOfflineSync(origin.LoggedOut, obj.Channel))
                {
                    _logger.LogWarning("丢弃迟到的角色同步：{PlayerName}({CharacterId}) 已离线，快照频道={Channel}，触发={Trigger}",
                        obj.Character.Name, obj.Character.Id, obj.Channel, trigger);
                    return;
                }

                origin.LoggedOut = obj.Channel == 0;

                var oldMap = origin.Character.Map;
                var oldLevel = origin.Character.Level;
                var oldJob = origin.Character.JobId;

                origin.Character = obj.Character;

                _masterServer.AccountGameManager.UpdateAccountGame(obj.AccountGame);

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    // GetTriggerDetail 会构造字符串：不加这层判断，参数求值在快照同步热路径上照常发生
                    _logger.LogDebug("玩家{PlayerName}已缓存, 操作:{TriggerDetail}",
                        obj.Character.Name, GetTriggerDetail(trigger, origin.Channel, obj.Channel));
                }

                SetState(origin);

                // 模块列表只取一次：下面最多四个通知分支，热路径上没必要反复读属性
                var modules = _masterServer.Modules;

                if (oldLevel != origin.Character.Level)
                {
                    // 等级变化通知
                    foreach (var module in modules)
                    {
                        await module.OnPlayerLevelChanged(origin);
                    }
                }

                if (oldJob != origin.Character.JobId)
                {
                    // 转职通知
                    foreach (var module in modules)
                    {
                        await module.OnPlayerJobChanged(origin);
                    }

                }

                if (oldMap != origin.Character.Map)
                {
                    // 地图切换
                    foreach (var module in modules)
                    {
                        await module.OnPlayerMapChanged(origin);
                    }
                }

                // 理论上这里只会被退出游戏（0），进入商城/拍卖（-1）触发
                if (origin.Channel != obj.Channel)
                {
                    var lastChannel = origin.Channel;
                    origin.Channel = obj.Channel;
                    foreach (var module in modules)
                    {
                        await module.OnPlayerServerChanged(origin, lastChannel);
                    }


                }
            }
        }

        /// <summary>
        /// 已登出（走过一次登出）的角色只允许通过 <see cref="CompleteLogin"/> 重新上线，
        /// 任何频道快照都不能把它写回在线。
        /// </summary>
        internal static bool IsStaleOfflineSync(bool loggedOut, int incomingChannel)
        {
            return loggedOut && incomingChannel != 0;
        }

        /// <summary>
        /// 账号登出兜底：把该账号名下所有在线角色置为离线（频道 0），
        /// 并走一次 <see cref="AbstractMasterModule.OnPlayerServerChanged"/>，让公会/队伍等离线逻辑执行。
        /// <para>
        /// 玩家在商城 / 拍卖行里直接断线时，频道侧已经没有角色可以同步，
        /// 中心服缓存的 <see cref="CharacterLiveObject.Channel"/> 会一直停在非 0 值
        /// （在线列表、<c>GetOnlinedPlayerCount</c> 都会认为他还在线），只能由这里兜底清理。
        /// </para>
        /// </summary>
        public async Task LogoffAccountCharacters(int accountId)
        {
            var characters = QueryLocal(x => x.Character.AccountId == accountId && x.Channel != 0);
            foreach (var chr in characters)
            {
                var lastChannel = chr.Channel;
                chr.Channel = 0;
                chr.LoggedOut = true;
                SetState(chr);

                foreach (var module in _masterServer.Modules)
                {
                    await module.OnPlayerServerChanged(chr, lastChannel);
                }
            }
        }

        static string GetTriggerDetail(SyncCharacterTrigger trigger, int oldChannel, int newChannel)
        {
            switch (trigger)
            {
                case SyncCharacterTrigger.LeaveChannel:
                    return "离开频道";
                case SyncCharacterTrigger.LevelChanged:
                    return "等级变化";
                case SyncCharacterTrigger.JobChanged:
                    return "职业变化";
                case SyncCharacterTrigger.Auto:
                    return "自动";
                case SyncCharacterTrigger.System:
                    return "系统";
                default:
                    return "未知";
            }
        }

        async Task BatchUpdateCore(IReadOnlyList<ProtoModel.PlayerSaveProto> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                await Update(list[i], SyncCharacterTrigger.System);
            }
        }

        public async Task BatchUpdateOrSave(IReadOnlyList<ProtoModel.PlayerSaveProto> list, bool saveDB)
        {
            await BatchUpdateCore(list);
            if (saveDB)
            {
                // 直接登记提交，不能再 Send：本方法经常已经在命令循环内部执行（gRPC 入口都进了 Send），
                // 命令循环内再 Send 会触发重入检测并抛异常。
                _masterServer.ServerManager.RequestCommit();
            }
        }

        public async Task UpdateOrSave(ProtoModel.PlayerSaveProto data, SyncCharacterTrigger trigger, bool saveDB)
        {
            await Update(data, trigger);
            if (saveDB)
            {
                _masterServer.ServerManager.RequestCommit();
            }
        }

        public void FlushCharacter(CharacterLiveObject o)
        {
            List<ProtoModel.BuddyProto> chrBuddies = [];
            var allMembers = o.Character.Data.BuddyList;
            foreach (var m in o.Character.Data.BuddyList)
            {
                var chr = _masterServer.CharacterManager.FindPlayerById(m.Id);
                if (chr != null)
                {
                    chrBuddies.Add(BuddyManager.GetChrBuddyDto(o.Character.Id, chr, m.Group));
                }
            }
            o.Character.Data.BuddyList.Clear();
            o.Character.Data.BuddyList.AddRange(chrBuddies);

            var day30 = _masterServer.GetCurrentTimeDateTimeOffset().AddDays(-30).ToUnixTimeMilliseconds();
            var fameDataIn30Days = o.Character.Data.FameLogs.Where(x => x.Time > day30);
            o.Character.Data.FameLogs.Clear();
            o.Character.Data.FameLogs.AddRange(fameDataIn30Days);
        }

        internal async Task<int> CompleteLogin(int playerId, int channel)
        {
            var d = FindPlayerById(playerId);
            if (d != null)
            {
                var lastChannel = d.Channel;
                d.Channel = channel;
                d.LoggedOut = false;
                d.ChannelNode = _masterServer.GetChannelServer(channel);

                if (lastChannel == 0)
                {
                    _logger.LogDebug("玩家{PlayerName} {TriggerDetail}", d.Character.Name, $"进入游戏（频道{channel}）");
                }
                else if (lastChannel == -1)
                {
                    _logger.LogDebug("玩家{PlayerName} {TriggerDetail}", d.Character.Name, $"离开商城（频道{channel}）");
                }
                else
                {
                    _logger.LogDebug("玩家{PlayerName} {TriggerDetail}", d.Character.Name, $"切换频道（从频道{lastChannel}到频道{channel}）");
                }


                foreach (var module in _masterServer.Modules)
                {
                    await module.OnPlayerServerChanged(d, lastChannel);
                }

                return d.Character.AccountId;
            }
            else
            {
                throw new BusinessFatalException($"未验证的玩家Id {playerId}。");
            }
        }

        async Task UpdateMap(int characterId, int mapId)
        {
            var chr = FindPlayerById(characterId);
            if (chr == null)
                return;

            // Update() 在快照携带新地图时也会触发 OnPlayerMapChanged。
            // 换图时「地图同步」和「角色快照」往往都在路上，先判一次可以避免同一次换图通知两遍。
            if (chr.Character.Map == mapId)
                return;

            chr.Character.Map = mapId;

            foreach (var module in _masterServer.Modules)
            {
                await module.OnPlayerMapChanged(chr);
            }
        }

        public async Task BatchUpdateMap(IReadOnlyList<ProtoModel.MapSyncProto> data)
        {
            for (int i = 0; i < data.Count; i++)
            {
                await UpdateMap(data[i].MasterId, data[i].MapId);
            }
        }

        public void Dispose()
        {
            _nameDataSource.Clear();
            _localData.Clear();
        }


        /// <summary>
        /// 获取用于展示的角色object
        /// </summary>
        /// <param name="charIds"></param>
        /// <returns></returns>
        public List<CharacterLiveObject> GetCharactersView(IEnumerable<int> charIds)
        {
            return Query(x => charIds.Contains(x.Id), x => charIds.Contains(x.Character.Id));
        }

        internal int GetOnlinedPlayerCount()
        {
            return QueryLocal().Where(x => x.ChannelNode != null).Count();
        }

        public bool CheckCharacterName(string name)
        {
            // 禁用名
            if (StringConstants.BLOCKED_NAMES.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return false;

            var bLength = GlobalVariable.Encoding.GetByteCount(name);
            if (bLength < 3 || bLength > 12)
                return false;

            if (!Regex.IsMatch(name, "^[a-zA-Z0-9\\u4e00-\\u9fa5]+$"))
                return false;

            if (_nameDataSource.ContainsKey(name))
                return false;

            using var dbContext = _dbContextFactory.CreateDbContext();
            return !dbContext.Characters.Any(x => !_localData.Keys.Contains(x.Id) && x.Name == name);
        }


        //public IDictionary<int, int[]> GetPlayerChannelPair(IEnumerable<CharacterViewObject> players)
        //{
        //    return players.Where(x => x != null).GroupBy(x => x.Channel).ToDictionary(x => x.Key, x => x.Select(y => y.Character.Id).ToArray());
        //}

        internal float GetChannelPlayerCount(int channelId)
        {
            return QueryLocal().Where(x => x.Channel == channelId).Count();
        }

        internal int[] GetOnlinedGMs()
        {
            var accIds = _masterServer.AccountManager.GetOnlinedGmAccId();
            return QueryLocal(x => x.ChannelNode != null && accIds.Contains(x.Character.AccountId)).Select(x => x.Character.Id).ToArray();
        }

        public List<int> GetOnlinedPlayerAccountId()
        {
            return QueryLocal(x => x.ChannelNode != null).Select(x => x.Character.AccountId).ToList();
        }

        public ProtoService.ShowOnlinePlayerResponse GetOnlinedPlayers()
        {
            var res = new ProtoService.ShowOnlinePlayerResponse();
            res.List.AddRange(QueryLocal(x => x.ChannelNode != null).Select(x => new ProtoModel.OnlinedPlayerInfoProto { Id = x.Character.Id, Channel = x.Channel, MapId = x.Character.Map, Name = x.Character.Name }));
            return res;
        }

        public ProtoService.NameChangeResponse ChangeName(ProtoService.NameChangeRequest request)
        {
            if (!_masterServer.CharacterManager.CheckCharacterName(request.NewName))
            {
                return new ProtoService.NameChangeResponse() { Code = (int)ChangeNameResponseCode.InvalidName };
            }

            var chr = FindPlayerById(request.MasterId);
            if (chr == null)
            {
                return new ProtoService.NameChangeResponse() { Code = (int)ChangeNameResponseCode.CharacterNotFound };
            }

            if (chr.Character.Level < 10)
            {
                return new ProtoService.NameChangeResponse() { Code = (int)ChangeNameResponseCode.Level };
            }

            if (chr != null)
            {
                chr.Character.Name = request.NewName;
            }

            return new ProtoService.NameChangeResponse();
        }

        /// <summary>
        /// 关监狱。结果码回给操作者（一元）；成功时**目标玩家**需要延长监狱时间，
        /// 他可能在别的频道，那部分由 master 推送。
        /// </summary>
        public async Task<ProtoService.CreateJailResponse> JailPlayer(ProtoService.CreateJailRequest request)
        {
            var res = new ProtoService.CreateJailResponse { Request = request };
            var targetChr = FindPlayerByName(request.TargetName);
            if (targetChr == null)
            {
                res.Code = 1;
                return res;
            }

            if (targetChr.Character.Jailexpire < _masterServer.getCurrentTime())
            {
                targetChr.Character.Jailexpire = _masterServer.getCurrentTime() + request.Minutes * 60000;
            }
            else
            {
                targetChr.Character.Jailexpire += request.Minutes * 60000;
                res.IsExtend = true;
            }
            SetState(targetChr);

            res.TargetId = targetChr.Character.Id;

            // 只推给被关押者：他要更新监狱到期时间
            await _masterServer.Transport.SendMessageN(Application.Shared.Message.ChannelRecvCode.Jail, res, [res.TargetId]);

            return res;
        }

        /// <summary>
        /// 解除监狱。结果码回给操作者（一元）；成功时通知目标玩家。
        /// </summary>
        public async Task<ProtoService.CreateUnjailResponse> UnjailPlayer(ProtoService.CreateUnjailRequest request)
        {
            var res = new ProtoService.CreateUnjailResponse { Request = request };
            var targetChr = FindPlayerByName(request.TargetName);
            if (targetChr == null)
            {
                res.Code = 1;
                return res;
            }

            if (targetChr.Character.Jailexpire < _masterServer.getCurrentTime())
            {
                res.Code = 2;
                return res;
            }
            targetChr.Character.Jailexpire = 0;
            SetState(targetChr);

            res.TargetId = targetChr.Character.Id;

            // 只推给被释放者
            await _masterServer.Transport.SendMessageN(Application.Shared.Message.ChannelRecvCode.Unjail, res, [res.TargetId]);

            return res;
        }

        protected override void CommitRemove(DBContext dbContext, CharacterEntity? dbModel, CharacterLiveObject localModel)
        {
            if (dbModel != null)
            {
                dbModel.IsDeleted = true;
            }
        }

        public void InsertNewCharacter(NewCharacterPreview obj)
        {
            obj.Character.Id = Interlocked.Increment(ref _localId);

            SetDirty(obj);

            _masterServer.AccountManager.UpdateAccountCharacterCacheByAdd(obj.Character.AccountId, obj.Character.Id);

            _ = _masterServer.DropYellowTip("[New Char]: " + obj.Account.Name + " has created a new character with IGN " + obj.Character.Name, true);
        }

        public bool RemoveCharacter(int chrId, int checkAccount)
        {
            var chr = FindPlayerById(chrId);
            if (chr != null && chr.Character.AccountId == checkAccount)
            {
                SetRemoved(chr);

                _masterServer.AccountManager.UpdateAccountCharacterCacheByRemove(checkAccount, chrId);
                return true;
            }
            return false;
        }
        #region Console
        public (List<CharacterResponseDto> Data, int Total) GetCharacterPagedData(int optionOnline, int pageIndex, int pageSize)
        {
            using var dbContext = _dbContextFactory.CreateDbContext();

            var onlinedPlayers = QueryLocal().Where(x => x.ChannelNode != null).Select(x => x.Character.Id).ToHashSet();

            var allData = dbContext.Characters.OrderByDescending(x => x.Level).ThenByDescending(x => x.Exp).ThenBy(x => x.Id).AsQueryable();
            if (optionOnline == 0)
            {
                allData = allData.Where(x => !onlinedPlayers.Contains(x.Id));
            }
            else if (optionOnline > 0)
            {
                allData = allData.Where(x => onlinedPlayers.Contains(x.Id));
            }

            var pagedData = allData.ToPage(pageIndex, pageSize).ProjectToType<CharacterResponseDto>().ToList();
            foreach (var item in pagedData)
            {
                item.IsOnline = onlinedPlayers.Contains(item.Id);
            }

            return (pagedData, allData.Count());
        }

        public CharacterResponseDto? GetCharacterDto(int id)
        {
            var chr = Find(id);

            return _mapper.Map<CharacterResponseDto>(chr);
        }
        #endregion
    }
}
