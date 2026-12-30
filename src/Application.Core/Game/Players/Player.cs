using Application.Core.Channel.Net;
using Application.Core.Game.Maps;
using Application.Core.Game.Players.PlayerProps;
using Application.Core.Game.Relation;
using Application.Core.Models;
using Application.Core.Server;
using Application.Core.Server.events;
using Application.Core.Server.maps;
using Application.Shared.Battle.Skills;
using Application.Shared.Objects;
using Application.Utility.Performance;
using Application.Utility.Pipeline;
using Application.Utility.Tickables;
using client;
using client.autoban;
using Google.Protobuf.Collections;

namespace Application.Core.Game.Players
{
    public partial class Player : AbstractAnimatedMapObject, IAnimatedMapObject, IMapObject, ILife, IClientPlayer, ICombatantObject, ILoopTickable
    {
        public int Channel => IsInExtraServer() ? -1 : ActualChannel;
        public int ActualChannel => Client.Channel;
        public virtual IChannelClient Client { get; private set; }
        /// <summary>
        /// offlineclient or channelclient.player disposed
        /// </summary>
        public bool IsOnlined => Client.IsOnlined;

        public PlayerBag Bag { get; set; }
        public PlayerActionCooldown ActionCooldowns { get; }
        public BuddyList BuddyList { get; set; }

        public RepeatedField<ProtoModel.RingProto> Rings { get; }
        public PlayerKeyMap KeyMap { get; set; }
        public List<FameLogObject> FameLogs { get; set; }


        public Player(IChannelClient client, IMap map, Point pos, ProtoModel.PlayerGetterProto o) : base(map, pos, 0)
        {
            Client = client;

            HP = o.Character.Hp;
            MaxHP = o.Character.Maxhp;
            MP = o.Character.Mp;
            MaxMP = o.Character.Maxmp;
            RemainingSp = o.Character.Sp.Split(",").Select(int.Parse).ToArray();
            JobModel = JobFactory.GetById(o.Character.JobId);
            Rings = o.RingSourceList;

            AutobanManager = new AutobanManager(this, o.Character.Data?.Autoban);
            ActionCooldowns = new();
            Skills = new(this);
            SkillMacros = new SkillMacro[5];

            MesoValue = new AtomicInteger(o.Character.Meso);
            ExpValue = new AtomicInteger(o.Character.Exp);
            GachaExpValue = new AtomicInteger(o.Character.Gachaexp);

            BuddyList = new BuddyList(this, o.Character.BuddyCapacity);

            KeyMap = new(this);

            PlayerTrockLocation = new(this, 5, 10);

            Events = new ();
            SavedLocations = new(this);

            Bag = new PlayerBag(this, o.Character.Equipslots, o.Character.Useslots, o.Character.Setupslots, o.Character.Etcslots);
            Monsterbook = new MonsterBook(this);

            FameLogs = new();

            if (JobModel.HasDragon())
            {
                dragon = new Dragon(this);
            }

            if (Client is ChannelClient)
            {
                AddWorldWatcher();

                UpdateActualRate();
            }
        }

        /// <summary>
        /// 是否正在商城 / 拍卖行里（此时角色已脱离世界，频道号对外表现为 -1）。
        /// <para>状态记在会话上：<see cref="IChannelClient.TradeServer"/> 非空即表示已进入。</para>
        /// </summary>
        public bool IsInExtraServer() => Client.TradeServer != null;

        public override int GetSourceId()
        {
            return Id;
        }

        public override string GetName()
        {
            return Name;
        }



        public long Period => 1_500;

        public long Next { get; private set; }

        public long MapDamagePeriod { get; } = YamlConfig.config.server.MAP_DAMAGE_OVERTIME_INTERVAL * YamlConfig.config.server.MAP_DAMAGE_OVERTIME_COUNT;
        public long MapDamageNext { get; set; }

        public TickableStatus Status { get; private set; }

        public virtual async Task OnTick(long now)
        {
            foreach (var item in getAllStatups().OfType<ITickable>())
            {
                await item.OnTick(now);
            }
            foreach (var item in Diseases.Values.OfType<ITickable>())
            {
                await item.OnTick(now);
            }

            await Bag.OnTick(now);

            if (MountModel != null)
            {
                await MountModel.OnTick(now);
            }

            foreach (var item in pets)
            {
                if (item != null)
                {
                    await item.OnTick(now);
                }
            }

            if (_mapEffect != null)
            {
                await _mapEffect.OnTick(now);

                if (_mapEffect.Status == TickableStatus.Remove)
                {
                    await SendPacket(_mapEffect.makeDestroyData());
                    _mapEffect = null;
                }
            }

            if (MapModel.getHPDec() > 0 && MapDamageNext <= now)
            {
                await doHurtHp();
                MapDamageNext = now + MapDamagePeriod;
            }

            if (Next <= now)
            {
                await ClearExpiredBuffs();
                await ClearExpiredDisease();

                await ClearExpiredSkills(now);
                await ClearExpiredQuests(now);
                await ClearExpiredSkillCooldown(now);

                Next = now + Period;
            }
        }

        public Task OpenNpc(int npcId, string? customeScript = null)
        {
            var script = customeScript ?? Client.CurrentServer.GetNpcScript(npcId);
            if (script != null)
            {
                var npcObj = MapModel.getNPCById(npcId);

                // 对话会 await 玩家回包；调用方（脚本/命令）通常在命令循环里，
                // 必须脱离循环，否则回包命令永远排不上队。
                ActorDetach.Forget(
                    () => Client.CurrentServer.NodeService.PluginManager.StartNpcConversation(Client, npcId, npcObj, script),
                    "StartNpcConversation");
            }

            return Task.CompletedTask;
        }
    }
}
