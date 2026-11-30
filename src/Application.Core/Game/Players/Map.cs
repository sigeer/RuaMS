using Application.Core.Channel.Net.Packets;
using Application.Core.Game.Items;
using Application.Core.Game.Maps;
using Application.Core.Game.Maps.AnimatedObjects;
using Application.Core.Game.Trades;
using Application.Core.Server.maps;
using Application.Shared.MapObjects.Summons;
using Application.Shared.WzEntity;
using Humanizer;
using System.Runtime.ConstrainedExecution;
using tools;
using static Application.Templates.Mob.MobTemplate;

namespace Application.Core.Game.Players
{
    public partial class Player
    {
        public override void Mount(IMap map)
        {
            base.Mount(map);
            Map = map.Id;
        }

        public override async Task OnMapObjectEnterFieldBroadcast(Func<IChannelClient, Task>? packetbakery)
        {
            foreach (Player chr in MapModel.getAllPlayers())
            {
                if (chr.Id == Id)
                {
                    continue;
                }

                var (_, newVision) = MapModel.RegisterPlayerVisibleObject(chr, this);
                if (newVision >= LifeScopeLevel)
                {
                    if (packetbakery != null)
                    {
                        await packetbakery.Invoke(chr.Client);
                    }
                }
            }

            var pets = getPets();
            foreach (var pet in pets)
            {
                if (pet != null)
                {
                    await MapModel.AddMapObject(pet, null);
                    await pet.sendSpawnData(Client);
                    // 对其他玩家显示的部分已经由 PacketCreator.spawnPlayerMapObject 完成了
                }
            }
            await CommitExcludedItemsAll();

            foreach (var summon in getSummonsValues())
            {
                await MapModel.spawnSummon(summon);
            }
        }

        public override async Task OnUnmounted()
        {
            await unregisterChairBuff();

            await releaseControlledMonsters();
            setChair(-1);

            foreach (Summon summon in getSummonsValues())
            {
                // 固定型召唤物完全销毁，跟随型召唤物仅在旧地图中销毁
                if (summon.MovementType == SummonMovementType.STATIONARY)
                {
                    await CancelBuff(BuffStat.PUPPET);
                }
                else
                {
                    await MapModel.RemoveMapObject(summon, p => summon.sendDestroyData(p.Client));
                }
            }

            var dragon = getDragon();
            if (dragon != null)
            {
                await MapModel.RemoveMapObject(dragon, p => dragon.sendDestroyData(p.Client));
            }

            foreach (var pet in getPets())
            {
                if (pet != null)
                {
                    // 似乎不需要另外再销毁
                    await MapModel.RemoveMapObject(pet, null);
                }
            }

            await base.OnUnmounted();
        }
        public int getMapId()
        {
            if (base.MapModel != null)
            {
                return MapModel.getId();
            }
            return Map;
        }
        public IMap getWarpMap(int map)
        {
            IMap warpMap;
            var eim = getEventInstance();
            if (eim != null)
            {
                warpMap = eim.getMapInstance(map);
            }
            else
            {
                warpMap = Client.getChannelServer().getMapFactory().getMap(map);
            }
            return warpMap;
        }

        private async Task EventChangingMap(int map)
        {
            var eim = getEventInstance();
            if (eim != null)
            {
                await eim.changedMap(this, map);
            }
        }

        private async Task EventAfterChangedMap(int map)
        {
            var eim = getEventInstance();
            if (eim != null)
            {
                await eim.afterChangedMap(this, map);
            }
        }

        public async Task ChangeMapBanish(MobBanTemplate? banishInfo)
        {
            if (banishInfo == null)
                return;

            if (banishInfo.Message != null)
            {
                await this.Pink(banishInfo.Message);
            }

            await ChangeMapByMapId(banishInfo.Map, findPortal: map => map.getPortal(banishInfo.PortalName) ?? map.getRandomPlayerSpawnpoint());
        }

        public Task changeMap(int map) => ChangeMapByMapId(map, findPortal: map => map.getRandomPlayerSpawnpoint());
        public Task changeMap(int map, int portal) => ChangeMapByMapId(map, findPortal: map => map.getPortal(portal));
        public Task changeMap(int map, string portal) => ChangeMapByMapId(map, findPortal: map => map.getPortal(portal));

        /// <summary>
        /// 
        /// </summary>
        /// <param name="mapId"></param>
        /// <param name="checkInstance">true: 玩家如果处于事件，则取事件内地图</param>
        /// <param name="findPortal">null: Portal0</param>
        /// <returns></returns>
        public async Task ChangeMapByMapId(int mapId, Func<IMap, IPortal?>? findPortal = null, bool checkInstance = true)
        {
            await EventChangingMap(mapId);
            IMap warpMap = checkInstance ? getWarpMap(mapId) : Client.getChannelServer().getMapFactory().getMap(mapId);
            var portal = (findPortal == null ? warpMap.getPortal(0) : findPortal(warpMap)) ?? warpMap.getPortal(0)!;
            await changeMapInternal(warpMap, portal.getPosition(), PacketCreator.getWarpToMap(warpMap, portal.getId(), this));
        }

        public async Task ChangeMap(IMap warpTo, Func<IMap, IPortal?>? findPortal = null, bool checkInstance = true)
        {
            await EventChangingMap(warpTo.Id);
            if (checkInstance)
            {
                warpTo = getWarpMap(warpTo.Id);
            }
            var portal = (findPortal == null ? warpTo.getPortal(0) : findPortal(warpTo)) ?? warpTo.getPortal(0)!;
            await changeMapInternal(warpTo, portal.getPosition(), PacketCreator.getWarpToMap(warpTo, portal.getId(), this));
        }

        public async Task ChangeMap(IMap warpTo, Point pos, bool checkInstance = true)
        {
            await EventChangingMap(warpTo.Id);
            if (checkInstance)
            {
                warpTo = getWarpMap(warpTo.Id);
            }
            await changeMapInternal(warpTo, pos, PacketCreator.getWarpToMap(warpTo, 0x80, pos, this));
        }


        public async Task changeMap(IMap to, int portal = 0)
        {
            await changeMap(to, to.getPortal(portal));
        }

        public async Task changeMap(IMap to, IPortal? pto)
        {
            await EventChangingMap(to.getId());
            pto ??= to.getPortal(0)!;
            var warpTo = getWarpMap(to.getId());
            await changeMapInternal(warpTo, pto.getPosition(), PacketCreator.getWarpToMap(warpTo, pto.getId(), this));
        }

        public async Task changeMap(IMap to, Point pos)
        {
            await EventChangingMap(to.getId());
            var warpTo = getWarpMap(to.getId());
            await changeMapInternal(warpTo, pos, PacketCreator.getWarpToMap(warpTo, 0x80, pos, this));
        }

        private async Task changeMapInternal(IMap to, Point pos, Packet warpPacket)
        {
            if (mapTransitioning)
                return;

            this.mapTransitioning.Set(true);

            await this.unregisterChairBuff();
            await closeTrade(TradeResult.UNSUCCESSFUL_ANOTHER_MAP);
            await this.closePlayerInteractions();

            await MapModel.removePlayer(this);
            if (isLoggedinWorld())
            {
                // 地图 → 地图是同辈调用：只投递，由目标地图的 owner 接管
                to.Post(async t =>
                {
                    setPosition(pos);

                    await SendPacket(warpPacket);
                    await t.addPlayer(this);
                    await EventAfterChangedMap(t.getId());

                    Client.CurrentServer.NodeService.BatchSynMapManager.Enqueue(new ProtoModel.MapSyncProto { MasterId = Id, MapId = t.getId() });
                });
            }
            else
            {
                Log.Warning("Chr {CharacterName} got stuck when moving to map {MapId}", getName(), to.getId());
                await Client.Disconnect(true, false);
            }
        }

        public bool isChangingMaps()
        {
            return this.mapTransitioning.Get();
        }

        public void setMapTransitionComplete()
        {
            this.mapTransitioning.Set(false);
        }


        /// <summary>
        /// 意义不明
        /// </summary>
        /// <param name="target"></param>
        /// <param name="pto"></param>
        /// <returns></returns>
        [Obsolete]
        public async Task forceChangeMap(IMap target, IPortal? pto = null)
        {
            // will actually enter the map given as parameter, regardless of being an eventmap or whatnot

            await EventChangingMap(MapId.NONE);

            var mapEim = target.getEventInstance();
            if (mapEim != null)
            {
                var playerEim = this.getEventInstance();
                if (playerEim != null)
                {
                    await playerEim.exitPlayer(this);
                }

                // thanks Thora for finding an issue with players not being actually warped into the target event map (rather sent to the event starting map)
                await mapEim.registerPlayer(this);
            }

            IMap to = target; // warps directly to the target intead of the target's map id, this allows GMs to patrol players inside instances.
            if (pto == null)
            {
                pto = to.getPortal(0)!;
            }
            await changeMapInternal(to, pto.getPosition(), PacketCreator.getWarpToMap(to, pto.getId(), this));

            await EventAfterChangedMap(to.Id);
        }

        private int getVisitedMapIndex(IMap map)
        {
            int idx = 0;

            foreach (WeakReference<IMap> mapRef in lastVisitedMaps)
            {
                if (mapRef.TryGetTarget(out var d) && map == d)
                    return idx;

                idx++;
            }

            return -1;
        }

        public void visitMap(IMap map)
        {
            int idx = getVisitedMapIndex(map);

            if (idx == -1)
            {
                if (lastVisitedMaps.Count == YamlConfig.config.server.MAP_VISITED_SIZE)
                {
                    lastVisitedMaps.RemoveAt(0);
                }
            }
            else
            {
                var mapRef = lastVisitedMaps.remove(idx);
                lastVisitedMaps.Add(mapRef);
                return;
            }

            lastVisitedMaps.Add(new(map));
        }

        public void setOwnedMap(IMap? map)
        {
            ownedMap = new(map);
        }

        public IMap? getOwnedMap()
        {
            if (ownedMap.TryGetTarget(out var d))
            {
                return d;

            }
            return null;
        }

        MapEffect? _mapEffect;
        public async Task startMapEffect(string msg, int itemId, int duration = 30000)
        {
            if (_mapEffect != null)
            {
                return;
            }
            _mapEffect = new MapEffect(msg, itemId, Client.CurrentServer.Node.getCurrentTime() + duration);
            await SendPacket(_mapEffect.makeStartData());
        }

        public async Task showMapOwnershipInfo(Player mapOwner)
        {
            long curTime = Client.CurrentServer.Node.getCurrentTime();
            if (nextWarningTime < curTime)
            {
                nextWarningTime = (long)(curTime + TimeSpan.FromMinutes(1).TotalMilliseconds); // show underlevel info again after 1 minute

                string medal = mapOwner.getMedalText();

                List<string> strLines = new();
                strLines.Add("");
                strLines.Add("");
                strLines.Add("");
                strLines.Insert(this.getClient().getChannelServer().getServerMessage().Count() == 0 ? 0 : 1, "Get off my lawn!!");

                await this.SendPacket(PacketCreator.getAvatarMega(mapOwner, medal, this.getClient().getChannel(), ItemId.ROARING_TIGER_MESSENGER, strLines, true));
            }
        }
        public async Task ForcedWarpOut()
        {
            // ForcedReturn 必定不在事件中
            await ChangeMapByMapId(MapModel.getForcedReturnId(), checkInstance: false);
        }

        /// <summary>
        /// 玩家与目标地图是否在同一大陆
        /// </summary>
        /// <param name="mapId"></param>
        /// <returns></returns>
        public bool IsSameContinent(int mapId)
        {
            return Client.CurrentCulture.GetStringMapTemplate(MapModel.Id)?.Continent == Client.CurrentCulture.GetStringMapTemplate(mapId)?.Continent;
        }
    }
}
