using Application.Core.Channel.DataProviders;
using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Gameplay;
using Application.Core.Game.Items;
using Application.Core.Game.Life;
using Application.Core.Game.Maps.AnimatedObjects;
using Application.Core.Game.Players.Models;
using Application.Core.Game.Players.Tickables;
using Application.Core.Game.Relation;
using Application.Core.Game.Skills;
using Application.Core.Mappers;
using Application.Core.Models;
using Application.Core.Server;
using Application.Core.Server.events;
using Application.Core.Server.life;
using Application.Core.Server.quest;
using Application.Core.ServerTransports;
using Application.Shared.Battle.Skills;
using Application.Shared.Events;
using Application.Shared.KeyMaps;
using Application.Shared.MapObjects.Summons;
using Application.Shared.Quest;
using Application.Templates.Skill;
using client;
using client.inventory;
using client.keybind;
using Google.Protobuf.Collections;
using net.server.guild;
using System.Runtime.ConstrainedExecution;
using tools;
using static Application.Core.Server.partyquest.CarnivalFactory;

namespace Application.Core.Channel.Services
{
    public class DataService
    {
        readonly IMapper _mapper;
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;
        Dictionary<int, List<ProtoModel.PLifeProto>> _plifeCache;
        public DataService(IMapper mapper, IChannelServerTransport transport, WorldChannelServer server)
        {
            _mapper = mapper;
            _transport = transport;
            _server = server;
            _plifeCache = new();
        }

        public ProtoModel.PlayerGetterProto? GetPlayerData(int channelId, string clientSession, int cid)
        {
            return _transport.GetPlayerData(clientSession, cid);
        }

        /// <summary>
        /// 丢弃该角色尚未刷出的旧快照，并等待已经发出的批次落地（登出/切服前调用）。
        /// <para>
        /// 必须等待：只摘 map 里的条目挡不住已经交给传输层的那批快照，它会在登出之后到达中心服，
        /// 把角色写回在线。返回之后，该角色不会再有任何旧快照在途中。
        /// </para>
        /// </summary>
        public Task DiscardPendingSync(int characterId)
        {
            return _server.BatchSyncPlayerManager.DiscardAndWaitAsync(characterId);
        }

        public async Task SaveChar(Player player, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown)
        {
            // 已离线的角色不能再把快照推回中心服（会覆盖登出后的状态）
            if (!player.IsOnlined)
                return;

            var dto = Deserialize(player, trigger);
            // 切换频道、进商城、离开商城时断线都要马上同步：
            // 这几步之后频道侧的数据会被丢弃或重新拉取，走批量队列会有竞态
            if (trigger == SyncCharacterTrigger.LeaveChannel)
                await _transport.SyncPlayer(dto, trigger);
            else
                _server.BatchSyncPlayerManager.Enqueue(dto);
        }

        //public void BatchSyncChar(List<Player> playerList, bool saveDB = false)
        //{
        //    List<ProtoModel.PlayerSaveProto> list = [];
        //    foreach (var player in playerList)
        //    {
        //        list.Add(Deserialize(player));
        //    }
        //    _transport.BatchSyncPlayer(list, saveDB);
        //}

        public async Task<Player?> Serialize(IChannelClient c, ProtoModel.PlayerGetterProto o)
        {
            if (o == null)
                return null;

            var mapManager = c.CurrentServer.getMapFactory();
            var mapModel = mapManager.getMap(o.Character.Map) ?? mapManager.getMap(MapId.HENESYS);

            var portal = mapModel.getPortal(o.Character.Spawnpoint);
            if (portal == null)
                portal = mapModel.getPortal(0)!;
            var player = new Player(c, mapModel, portal.getPosition(), o);

            _mapper.Map(o.Character, player);

            player.Monsterbook.LoadData(o.Character.Data.MonsterBooks);

            // 余额、现金仓都不进频道状态：它们全程由中心服持有，需要时现查。
            // 愿望单只是显示用的快照，进商城时也会被中心服那份覆盖
            player.LoadWishList(o.Character.Data.WishItems);

            player.Link = o.Link == null ? null : new CharacterLink(o.Link.Name, o.Link.Level);


            player.PendantOfSpiritEquippedTime = o.Character.PendantOfSpiritEquippedTime;
            // 重新登录时，只计算当日的在线时长
            if (o.LoginInfo.LastChannel == 0)
            {
                if (o.Character.PendantOfSpiritEquippedTime > 0)
                {
                    var date = DateTimeOffset.FromUnixTimeMilliseconds(o.Character.PendantOfSpiritEquippedTime);
                    var now = _server.GetCurrentTimeDateTimeOffset();
                    if (date.Date != now.Date)
                    {
                        player.PendantOfSpiritEquippedTime = new DateTimeOffset(now.Date).ToUnixTimeMilliseconds();
                    }
                }
            }

            var bagMapping = new Dictionary<InventoryType, RepeatedField<ProtoModel.ItemProto>>()
            {
                { InventoryType.EQUIP, o.Character.Data.Bag.EquipInv},
                { InventoryType.USE, o.Character.Data.Bag.UseInv},
                { InventoryType.SETUP, o.Character.Data.Bag.SetupInv},
                { InventoryType.ETC, o.Character.Data.Bag.EtcInv},
                { InventoryType.CASH, o.Character.Data.Bag.CashInv},
                { InventoryType.EQUIPPED, o.Character.Data.Bag.EquippedInv}
            };

            int sandboxCheck = 0x0;
            foreach (var kw in bagMapping)
            {
                var invType = kw.Key;

                var chrInv = player.Bag[invType];
                foreach (var item in kw.Value)
                {
                    sandboxCheck |= item.Flag;

                    var itemObj = _server.Mapper.Map<Item>(item);
                    await chrInv.PutItem((short)item.Position, itemObj, true);

                    if (itemObj is Pet petObj)
                    {
                        if (item.PetInfo.PetSlot >= 0)
                        {
                            player.SetPet((sbyte)item.PetInfo.PetSlot, petObj);
                        }
                    }
                }
            }

            if ((sandboxCheck & ItemConstants.SANDBOX) == ItemConstants.SANDBOX)
            {
                player.setHasSandboxItem();
            }
            player.CheckMarriageData();

            player.Storage = new Storage(player,
                o.AccountGame.Data.Storage.OwnerId, (byte)o.AccountGame.Data.Storage.Slots, o.AccountGame.Data.Storage.Meso,
                _mapper.Map<Item[]>(o.AccountGame.Data.Storage.Items));
            player.GachaponStorage = new(player, o.Character.Data.GachaponStorage.Meso, _mapper.Map<Item[]>(o.Character.Data.GachaponStorage.Items));


            c.SetAccount(_mapper.Map<AccountInfoModel>(o.Account));
            c.SetPlayer(player);

            player.PlayerTrockLocation.LoadData(o.Character.Data.TrockLocations);
            player.AreaInfo = o.Character.Data.Areas.ToDictionary(x => (short)x.Area, x => x.Info);

            player.Events = o.Character.Data.Events.ToDictionary(x => x.Name, x => x.Info);

            var statusFromDB = o.Character.Data.QuestStatuses;
            foreach (var item in statusFromDB)
            {
                var q = Quest.getInstance(item.QuestId);
                QuestStatus status = new QuestStatus(q, (QuestStatus.Status)item.Status);
                long cTime = item.Time;
                if (cTime > -1)
                {
                    status.setCompletionTime(cTime * 1000);
                }

                long eTime = item.Expires;
                if (eTime > 0)
                {
                    status.setExpirationTime(eTime);
                }

                status.setForfeited(item.Forfeited);
                status.setCompleted(item.Completed);
                player.Quests.AddOrUpdate(q.getId(), status);


                foreach (var progress in item.Progress)
                {
                    status.setProgress(progress.ProgressId, progress.Progress);
                }
                foreach (var medalMap in item.MedalMap)
                {
                    status.addMedalMap(medalMap.MapId);
                }
            }
            player.QuestRecordEx = o.Character.Data.QuestRecordEx.Select(x => (x.Area, player.GetQuestRecordEx((ExQuestId)x.Area, x.Info)))
                .Where(x => x.Item2 != null).ToDictionary(x => (short)x.Area, x => x.Item2!);

            player.Skills.LoadData(o.Character.Data.Skills);

            foreach (var item in o.Character.Data.CoolDowns)
            {
                int skillid = item.SkillId;
                long length = item.Length;
                long startTime = item.StartTime;
                if (skillid != Corsair.BATTLE_SHIP_HP && (length + startTime < c.CurrentServer.Node.getCurrentTime()))
                {
                    continue;
                }
                player.giveCoolDowns(skillid, startTime, length);
            }


            foreach (var item in o.Character.Data.SkillMacros)
            {
                player.SkillMacros[item.Position] = new SkillMacro(item.Skill1, item.Skill2, item.Skill3, item.Name, item.Shout, item.Position);
            }

            player.KeyMap.LoadData(o.Character.Data.KeyMaps);
            player.SavedLocations.LoadData(o.Character.Data.SavedLocations);

            player.FameLogs = _mapper.Map<List<FameLogObject>>(o.Character.Data.FameLogs);

            foreach (var card in o.NewYearCards)
            {
                player.addNewYearRecord(_mapper.Map<NewYearCardObject>(card));
            }

            var mountItem = player.Bag[InventoryType.EQUIPPED].getItem(EquipSlot.Mount);
            var mountModel = new Mount(player, mountItem?.getItemId() ?? 0);
            player.SetMount(mountModel);

            // Quickslot key config
            if (o.AccountGame.Data.QuickSlot != null)
            {
                var bytes = LongTool.LongToBytes(o.AccountGame.Data.QuickSlot.LongValue);
                player.QuickSlotLoaded = bytes;
                player.QuickSlotKeyMapped = new QuickslotBinding(bytes);
            }

            player.BuddyList.LoadFromRemote(_mapper.Map<BuddyCharacter[]>(o.Character.Data.BuddyList));
            await player.UpdateLocalStats(true);
            return player;
        }

        public ProtoModel.PlayerSaveProto Deserialize(Player player, SyncCharacterTrigger trigger = SyncCharacterTrigger.Unknown)
        {
            List<ProtoModel.QuestStatusProto> questStatusList = new();
            foreach (var qs in player.getQuests())
            {
                var questDto = new ProtoModel.QuestStatusProto()
                {
                    Characterid = player.Id,
                    Expires = qs.getExpirationTime(),
                    Status = (int)qs.getStatus(),
                    Time = (int)(qs.getCompletionTime() / 1000),
                    QuestId = qs.getQuestID(),
                    Completed = qs.getCompleted(),
                    Forfeited = qs.getForfeited(),
                };
                questDto.MedalMap.AddRange(qs.getMedalMaps().Select(x => new ProtoModel.MedalMapProto { MapId = x }));
                questDto.Progress.AddRange(qs.getProgress().Select(x => new ProtoModel.QuestProgressProto { ProgressId = x.Key, Progress = x.Value }));
                questStatusList.Add(questDto);
            }

            bool hasQuickSlotChanged = player.QuickSlotLoaded == null
                ? player.QuickSlotKeyMapped != null
                : !player.QuickSlotKeyMapped!.GetKeybindings().SequenceEqual(player.QuickSlotLoaded);

            var quickSlotDto = hasQuickSlotChanged
                ? new ProtoModel.QuickSlotProto()
                {
                    LongValue = LongTool.BytesToLong(player.QuickSlotKeyMapped!.GetKeybindings()),
                }
                : null;

            var playerDto = _mapper.Map<ProtoModel.CharacterProto>(player);

            if (trigger == SyncCharacterTrigger.LeaveChannel && player.MapModel.getForcedReturnId() != MapId.NONE)
            {
                playerDto.Map = player.MapModel.getForcedReturnId();
            }

            if (player.MapModel == null || player.MapModel.getId() == 610020000 || player.MapModel.getId() == 610020001)
            {
                // reset to first spawnpoint on those maps
                playerDto.Spawnpoint = 0;
            }
            else
            {
                var closest = player.MapModel.findClosestPlayerSpawnpoint(player.getPosition());
                playerDto.Spawnpoint = closest?.getId() ?? 0;
            }

            var saveDto = new ProtoModel.PlayerSaveProto()
            {
                Channel = player.Channel,
                Character = playerDto
            };
            var data = new ProtoModel.CharacterDataProto() { Bag = new ProtoModel.CharacterBagDataProto(), GachaponStorage = new ProtoModel.StorageProto() };
            saveDto.Character.Data = data;

            data.Autoban = player.AutobanManager.ToProto();

            data.FameLogs.AddRange(_mapper.Map<ProtoModel.FameLogRecordProto[]>(player.FameLogs));
            data.Areas.AddRange(player.AreaInfo.Select(x => new ProtoModel.AreaProto() { Area = x.Key, Info = x.Value }));
            data.QuestRecordEx.AddRange(player.QuestRecordEx.Select(x => new ProtoModel.AreaProto() { Area = x.Key, Info = x.Value.ToString() }));
            data.MonsterBooks.AddRange(player.Monsterbook.ToDto());
            data.SavedLocations.AddRange(player.SavedLocations.ToDto());
            data.Events.AddRange(player.Events.Select(x => new ProtoModel.EventProto { Characterid = player.Id, Name = x.Key, Info = x.Value }));
            data.Skills.AddRange(player.Skills.ToDto());
            data.SkillMacros.AddRange(_mapper.Map<ProtoModel.SkillMacroProto[]>(player.SkillMacros.Where(x => x != null)));
            data.TrockLocations.AddRange(player.PlayerTrockLocation.ToDto());
            data.KeyMaps.AddRange(player.KeyMap.ToDto());
            data.QuestStatuses.AddRange(questStatusList);

            data.WishItems.AddRange(player.WishList);
            data.CoolDowns.AddRange(_mapper.Map<ProtoModel.CoolDownProto[]>(player.getAllCooldowns()));

            var bagMapping = new Dictionary<InventoryType, RepeatedField<ProtoModel.ItemProto>>()
            {
                { InventoryType.EQUIP, data.Bag.EquipInv},
                { InventoryType.USE, data.Bag.UseInv},
                { InventoryType.SETUP, data.Bag.SetupInv},
                { InventoryType.ETC, data.Bag.EtcInv},
                { InventoryType.CASH, data.Bag.CashInv},
                { InventoryType.EQUIPPED, data.Bag.EquippedInv}
            };
            foreach (var kw in bagMapping)
            {
                foreach (var invItem in player.Bag[kw.Key].list())
                {
                    kw.Value.Add(_server.Mapper.Map<ProtoModel.ItemProto>(invItem));
                }
            }
            // 余额、现金仓不在频道侧，这里不带上去：中心服在同步时保留自己那份
            // （见 CharacterManager.Update：在商城 / 拍卖行里断线的 trigger 一律以中心服为准）
            saveDto.AccountGame = new ProtoModel.AccountGameProto()
            {
                Id = playerDto.AccountId,
                Data = new ProtoModel.AccountGameDataProto()
                {
                    Storage = new ProtoModel.StorageProto
                    {
                        OwnerId = playerDto.AccountId,
                        Meso = player.Storage.Meso,
                        Slots = player.Storage.Slots,
                    },
                    QuickSlot = quickSlotDto,
                }

            };
            saveDto.AccountGame.Data.Storage.Items.AddRange(player.Storage.GetItems().Select(x => _server.Mapper.Map<ProtoModel.ItemProto>(x)));
            data.GachaponStorage.Meso = player.GachaponStorage.Meso;
            data.GachaponStorage.Items.AddRange(player.GachaponStorage.GetItems().Select(x => _server.Mapper.Map<ProtoModel.ItemProto>(x)));
            return saveDto;
        }

        public async Task CompleteLogin(WorldChannel server, Player player, ProtoModel.PlayerGetterProto playerObject)
        {
            await _transport.SetPlayerOnlined(player.Id, player.ActualChannel);
            await player.MapModel.Send(async map =>
            {
                var now = server.Node.getCurrentTime();

                await player.SendPacket(PacketCreator.getCharInfo(player));

                await RecoverCharacterBuff(now, playerObject.Buff, player);

                if (!player.isHidden() && player.isGM() && YamlConfig.config.server.USE_AUTOHIDE_GM)
                {
                    await player.toggleHide(true);
                }

                await map.addPlayer(player);

                await player.sendKeymap();
                await player.sendQuickmap();
                await player.sendMacros();

                // pot bindings being passed through other characters on the account detected thanks to Croosade dev team
                var autohpPot = player.KeyMap.GetData((int)KeyCode.VirtualAutoPotionHP);
                await player.SendPacket(PacketCreator.sendAutoHpPot(autohpPot != null ? autohpPot.getAction() : 0));

                var autompPot = player.KeyMap.GetData((int)KeyCode.VirtualAutoPotionMP);
                await player.SendPacket(PacketCreator.sendAutoMpPot(autompPot != null ? autompPot.getAction() : 0));

                await player.SendPacket(PacketCreator.updateBuddylist(player.BuddyList.getBuddies()));

                // 有必要？
                await player.SendPacket(PacketCreator.updateGender(player));

                //退出游戏/切换频道会退出聊天室，那这里的方法又有什么用？
                // player.checkMessenger();
                await player.SendPacket(PacketCreator.enableReport());

                await player.changeSkillLevel(SkillFactory.GetSkillTrust(10000000 * player.getJobType() + 12), (sbyte)(player.getLinkedLevel() / 10), 20, -1);

                var mount = player.getMount();   // thanks Ari for noticing a scenario where Silver Mane quest couldn't be started
                if (mount != null && mount.getItemId() != 0)
                {
                    await player.SendPacket(PacketCreator.updateMount(player.getId(), mount, false));
                }

                await player.ReloadQuestExpirations(now, playerObject.LoginInfo.LastChannel <= 0);

                if (player.isRidingBattleship())
                {
                    await player.announceBattleshipHp();
                }

                if (server.GetAllScriptableNpcs().Count() > 0)
                {
                    await player.SendPacket(PacketCreator.SetScriptableNPC(server.GetAllScriptableNpcs()));
                }

                if (playerObject.LoginInfo.LastChannel == 0)
                {
                    player.setLoginTime(server.Node.GetCurrentTimeDateTimeOffset());
                    await player.SendPacket(PacketCreator.SyncHpMpAlert(player.HpAlert, player.MpAlert));
                }

                var guild = player.GetGuild();
                if (guild != null)
                {
                    await player.SendPacket(GuildPackets.ShowGuildInfo(guild));
                }

                var alliance = player.GetAlliance();
                if (alliance != null)
                {
                    await player.SendPacket(GuildPackets.UpdateAllianceInfo(alliance));
                    await player.SendPacket(GuildPackets.allianceNotice(alliance.AllianceId, alliance.Notice));
                }

                if (!await player.CheckJail())
                {
                    server.NodeService.RemoteCallService.RunEventAfterLogin(player, playerObject.RemoteCallList);

                    if (playerObject.LoginInfo.LastChannel == 0)
                    {
                        // 事件召回可能立刻把玩家送去另一张图，必须在玩家当前所属的地图上发起
                        await server.EventRecallManager.recallEventInstance(player);
                    }
                }
            });
        }

        public ProtoModel.PlayerBuffProto DeserializeBuff(Player player)
        {
            var data = new ProtoModel.PlayerBuffProto();
            data.Buffs.AddRange(player.getAllBuffs().Select(x =>
            {
                var o = new ProtoModel.BuffProto
                {
                    SkillLevel = x.Effect.SkillLevel,
                    SourceId = x.Effect.getBuffSourceId(),
                    StartTime = x.StartTime,
                    ExpiredAt = x.ExpiredAt
                };
                o.Stats.AddRange(x.EffectStats.Select(y => new ProtoModel.BuffStatProto { Value = y.Value, BuffStat = y.BuffState.ToString() }));
                return o;
            }));
            data.Diseases.AddRange(player.Diseases.Select(x => new ProtoModel.DiseaseProto
            {
                DiseaseBit = (int)x.Key,
                StartTime = x.Value.StartTime,
                ExpiredAt = x.Value.ExpiredAt,
                MobSkillId = x.Value.Effect.getId().type.getId(),
                MobSkillLevel = x.Value.Effect.getId().level
            }));
            return data;
        }

        public void SaveBuff(Player player)
        {
            _transport.SendBuffObject(player.getId(), DeserializeBuff(player));
        }

        async Task RecoverCharacterBuff(long now, ProtoModel.PlayerBuffProto buffdto, Player player)
        {
            Dictionary<StatEffect, Dictionary<BuffStat, EffectBuff>> buffData = [];
            foreach (var item in buffdto.Buffs)
            {
                if (item.ExpiredAt <= now)
                {
                    continue;
                }

                var statEffect = item.SourceId > 0
                    ? SkillFactory.GetSkillTrust(item.SourceId).getEffect(item.SkillLevel)
                    : ItemInformationProvider.getInstance().getItemEffect(-item.SourceId);

                if (statEffect != null)
                {
                    List<BuffStatValue> statups = [];
                    foreach (var y in item.Stats)
                    {
                        if (BuffStatUtils.TryParse(y.BuffStat, out BuffStat stat))
                        {
                            statups.Add(new BuffStatValue(stat, y.Value));
                        }
                    }

                    if (statups.Count == 0)
                    {
                        continue;
                    }

                    buffData[statEffect] = statups.Select(x => Player.GetPlayerBuffStatValueHolder(player, x.BuffState, statEffect, item.StartTime, item.ExpiredAt, x.Value)).ToDictionary(x => x.BuffStat);
                }
            }

            if (buffData.Count > 0)
            {
                // 进入地图时，spawnPlayerMapObject包含remote buff
                await player.RegisterEffects(buffData, true);
            }

            foreach (var item in buffdto.Diseases)
            {
                var disease = BuffStatUtils.FromBit(item.DiseaseBit);
                if (disease == null || !DiseaseInfo.IsDisease(disease.Value) || item.ExpiredAt <= now)
                {
                    continue;
                }

                var skill = MobSkillFactory.getMobSkillOrThrow((MobSkillType)item.MobSkillId, item.MobSkillLevel);
                var dis = new EffectDebuff(player,
                    disease.Value,
                    skill,
                    item.StartTime,
                    item.ExpiredAt,
                    skill.getX()
                    );
                player.Diseases[disease.Value] = dis;
                await player.SendPacket(BuffPackets.GiveBuff(player, dis));
            }
        }

        public void CreatePLife(Player chr, int lifeId, string lifeType, int mobTime = -1)
        {
            if (lifeType == LifeType.Monster)
            {
                var mob = LifeFactory.Instance.getMonster(lifeId);
                if (mob == null)
                {
                    chr.Notice("You have entered an invalid mob id.");
                    return;
                }
            }

            if (lifeType == LifeType.NPC)
            {
                var npc = LifeFactory.Instance.getNPC(lifeId);
                if (npc == null)
                {
                    chr.Notice("You have entered an invalid npc id.");
                    return;
                }
            }

            int mapId = chr.getMapId();
            var checkpos = chr.getMap().getGroundBelow(chr.getPosition());
            int xpos = checkpos.X;
            int ypos = checkpos.Y;
            int fh = chr.getMap().Footholds.FindBelowFoothold(checkpos)!.getId();

            _ = _transport.SendCreatePLife(new ProtoService.CreatePLifeRequest
            {
                MasterId = chr.Id,
                Data = new ProtoModel.PLifeProto
                {
                    LifeId = lifeId,
                    Cy = ypos,
                    MapId = mapId,
                    Type = lifeType,
                    X = xpos,
                    Y = ypos,
                    Fh = fh,
                    Mobtime = mobTime,
                    Rx0 = xpos + 50,
                    Rx1 = xpos - 50,
                    Team = -1,
                }
            });
        }

        public void RemovePLife(Player chr, string lifeType, int lifeId = -1)
        {
            var pos = chr.getPosition();
            _ = _transport.SendRemovePLife(new ProtoService.RemovePLifeRequest { LifeId = lifeId, LifeType = lifeType, MapId = chr.getMapId(), MasterId = chr.Id, PosX = pos.X, PosY = pos.Y });
        }

        public void LoadAllPLife()
        {
            _plifeCache = _transport.RequestPLifeByMapId(new ProtoService.GetPLifeByMapIdRequest()).List.GroupBy(x => x.MapId).ToDictionary(x => x.Key, x => x.ToList());
        }

        internal List<ProtoModel.PLifeProto> LoadPLife(int mapId)
        {
            return _plifeCache.GetValueOrDefault(mapId, []);
        }

        private Dictionary<int, List<DropEntry>> reactorDropData = new();
        public void LoadAllReactorDrops()
        {
            var allItems = _transport.RequestAllReactorDrops();
            reactorDropData = allItems.Items.GroupBy(x => x.DropperId).ToDictionary(x => x.Key, x => _mapper.Map<List<DropEntry>>(x.ToArray()));
        }

        public void ClearReactorDrops()
        {
            reactorDropData.Clear();
        }

        public List<DropEntry> GetReactorDrops(int reactorId)
        {
            return reactorDropData.GetValueOrDefault(reactorId) ?? [];
        }


        //public QueryChannelExpeditionResponse GetExpeditionInfo()
        //{
        //    var res = new QueryChannelExpeditionResponse();
        //    foreach (var channel in _server.Servers.Values)
        //    {
        //        var item = new ProtoModel.ChannelExpeditionProto() { Channel = channel.getId() };

        //        var expeds = channel.getExpeditions();
        //        foreach (var exped in expeds)
        //        {
        //            var dto = new ExpeditionInfoProto
        //            {
        //                LeaderId = exped.getLeader().Id,
        //                Status = exped.isRegistering() ? 1 : 0,
        //                Type = exped.getType().ordinal()
        //            };
        //            dto.Members.AddRange(exped.getMembers().Select(x => new ExpeditionMemberProto { Id = x.Key, Name = x.Value }).OrderBy(x => x.Id == dto.LeaderId));
        //            item.Expeditions.Add(dto);
        //        }
        //        res.List.Add(item);
        //    }
        //    return res;
        //}
    }
}
