using Application.Core.Channel.DataProviders;
using Application.Core.Channel.DueyService;
using Application.Core.Client.inventory;
using Application.Core.Game.Items;
using Application.Core.Game.Life;
using Application.Core.Game.Relation;
using Application.Core.Game.Trades;
using Application.Core.Model;
using Application.Core.Models;
using Application.Core.Server;
using Application.Shared.Battle.Skills;
using Application.Templates.Character;
using Application.Templates.Item.Pet;
using client.inventory;
using Google.Protobuf.Collections;
using Google.Protobuf.WellKnownTypes;
using net.server;

namespace Application.Core.Mappers
{
    /// <summary>
    /// Proto &lt;-&gt; Object
    /// </summary>
    public class ProtoMapper : IRegister
    {
        public void Register(TypeAdapterConfig config)
        {
            config.NewConfig<Timestamp, DateTimeOffset?>()
                .MapWith(src => src == null ? (DateTimeOffset?)null : src.ToDateTimeOffset());
            config.NewConfig<DateTimeOffset?, Timestamp>()
                .MapWith(src => src.HasValue ? Timestamp.FromDateTimeOffset(src.Value) : null!);

            config.NewConfig<Timestamp, DateTimeOffset>()
                .MapWith(src => src.ToDateTimeOffset());
            config.NewConfig<DateTimeOffset, Timestamp>()
                .MapWith(src => Timestamp.FromDateTimeOffset(src));

            config.NewConfig<DateTime, Timestamp>().MapWith(src => Timestamp.FromDateTime(src.ToUniversalTime()));
            config.NewConfig<Timestamp, DateTime>().MapWith(src => src.ToDateTime());

            config.NewConfig<ProtoModel.RankCharacterProto, RankedCharacterInfo>()
                .ConstructUsing(x => new RankedCharacterInfo(x.Rank, x.Level, x.Name));

            config.NewConfig<ProtoModel.CharacterProto, Player>()
                            .ConstructUsing(src => (Player)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Player)))
                            .Map(x => x.RemainingSp, x => TranslateArray(x.Sp))
                            .Map(dest => dest.JobModel, src => JobFactory.GetById(src.JobId))
                            .Ignore(dest => dest.JobId);

            config.NewConfig<Player, ProtoModel.CharacterProto>()
                            .Map(x => x.Map, x => x.getMapId())
                            .Map(x => x.Sp, x => string.Join(",", x.RemainingSp))
                            .Map(x => x.Meso, x => x.MesoValue.get())
                            .Map(x => x.Exp, x => x.ExpValue.get())
                            .Map(x => x.Gachaexp, x => x.GachaExpValue.get())
                            .Map(x => x.BuddyCapacity, x => x.BuddyList.Capacity)
                            .Map(x => x.Equipslots, x => x.Bag[InventoryType.EQUIP].getSlotLimit())
                            .Map(x => x.Useslots, x => x.Bag[InventoryType.USE].getSlotLimit())
                            .Map(x => x.Etcslots, x => x.Bag[InventoryType.ETC].getSlotLimit())
                            .Map(x => x.Setupslots, x => x.Bag[InventoryType.SETUP].getSlotLimit())
                            .Map(x => x.MountLevel, x => x.MountModel == null ? 1 : x.MountModel.getLevel())
                            .Map(x => x.MountExp, x => x.MountModel == null ? 0 : x.MountModel.getExp())
                            .Map(x => x.Mounttiredness, x => x.MountModel == null ? 0 : x.MountModel.getTiredness())
                            .Map(x => x.Hp, x => x.HP)
                            .Map(x => x.Mp, x => x.MP)
                            .Map(x => x.Maxhp, x => x.MaxHP)
                            .Map(x => x.Maxmp, x => x.MaxMP);

            config.NewConfig<ProtoModel.AccountInfoProto, AccountInfoModel>();

            #region Item
            config.NewConfig<ProtoModel.ItemProto, Pet>()
                 .ConstructUsing(source => new Pet(ItemInformationProvider.getInstance().GetPetTemplate(source.Itemid)!, (short)source.Position, source.PetInfo!.Petid))
                .Map(x => x.Fullness, x => Math.Min(Limits.MaxFullness, x.PetInfo!.Fullness))
                .Map(x => x.Level, x => Math.Min(Limits.MaxPetLevel, x.PetInfo!.Level))
                .Map(x => x.Tameness, x => Math.Min(Limits.MaxTameness, x.PetInfo!.Closeness))
                .Map(x => x.PetAttribute, x => x.PetInfo!.Flag)
                .Map(x => x.PetSkill, x => x.PetInfo!.PetSkill)
                .Map(dest => dest.ExcludeItems, src => src.PetInfo.ExcludedItems.ToHashSet())
                .AfterMapping((rs, dest) =>
                {
                    SetItemCommon(rs, dest);

                    dest.Name = rs.PetInfo!.Name;
                });

            config.NewConfig<Pet, ProtoModel.ItemProto>()
                .Inherits<Item, ProtoModel.ItemProto>()
                .Map(x => x.PetInfo, x => new ProtoModel.PetProto
                {
                    Closeness = Math.Min(Limits.MaxTameness, x.Tameness),
                    Fullness = Math.Min(Limits.MaxFullness, x.Fullness),
                    Level = Math.Min(Limits.MaxPetLevel, (int)x.Level),
                    Flag = x.PetAttribute,
                    Name = x.Name,
                    Petid = x.getUniqueId(),
                    PetSlot = x.PetSlot,
                    PetSkill = x.PetSkill,
                })
                .AfterMapping((src, dest) =>
                {
                    dest.PetInfo!.ExcludedItems.AddRange(src.ExcludeItems);
                });

            config.NewConfig<ProtoModel.ItemProto, Item>()
                .MapWith(src => MapItem(src));

            config.NewConfig<Item, ProtoModel.ItemProto>()
                .Map(dest => dest.Owner, source => source.getOwner())
                .Map(dest => dest.Itemid, source => source.getItemId())
                .Map(dest => dest.Quantity, source => source.getQuantity())
                .Map(dest => dest.Flag, source => source.Flag)
                .Map(dest => dest.Expiration, source => source.getExpiration())
                .Map(dest => dest.GiftFrom, source => source.getGiftFrom())
                .Map(dest => dest.Position, source => source.getPosition())
                .Map(dest => dest.Sn, source => source.getSN())
                .Include<Pet, ProtoModel.ItemProto>()
                .Include<Equip, ProtoModel.ItemProto>();


            config.NewConfig<ProtoModel.RingProto, RingSourceModel>().TwoWays();

            config.NewConfig<ProtoModel.ItemProto, Equip>()
                    .ConstructUsing(source => new Equip(ItemInformationProvider.getInstance().GetEquipTemplate(source.Itemid)!, (short)source.Position, source.UniqueId))
                    .AfterMapping((rs, dest, ctx) =>
                    {
                        SetItemCommon(rs, dest);

                        dest.setAcc(rs.EquipInfo!.Acc);
                        dest.setAvoid(rs.EquipInfo!.Avoid);
                        dest.setDex(rs.EquipInfo!.Dex);
                        dest.setHands(rs.EquipInfo!.Hands);
                        dest.setHp(rs.EquipInfo!.Hp);
                        dest.setInt(rs.EquipInfo!.Int);
                        dest.setJump(rs.EquipInfo!.Jump);
                        dest.setVicious(rs.EquipInfo!.Vicious);
                        dest.setLuk(rs.EquipInfo!.Luk);
                        dest.setMatk(rs.EquipInfo!.Matk);
                        dest.setMdef(rs.EquipInfo!.Mdef);
                        dest.setMp(rs.EquipInfo!.Mp);
                        dest.setSpeed(rs.EquipInfo!.Speed);
                        dest.setStr(rs.EquipInfo!.Str);
                        dest.setWatk(rs.EquipInfo!.Watk);
                        dest.setWdef(rs.EquipInfo!.Wdef);
                        dest.EmptySlot = (byte)rs.EquipInfo.EmptySlot;
                        dest.SuccessSlot = (byte)rs.EquipInfo.SuccessSlot;
                        dest.FailSlot = (byte)rs.EquipInfo.FailSlot;
                        dest.setItemExp(rs.EquipInfo!.Itemexp);
                        dest.setItemLevel((byte)rs.EquipInfo!.Itemlevel);
                        dest.HasSkill = rs.EquipInfo.HasSkill;
                    });

            config.NewConfig<Equip, ProtoModel.ItemProto>()
                .Inherits<Item, ProtoModel.ItemProto>()
                .Map(dest => dest.EquipInfo, source => source);

            config.NewConfig<Equip, ProtoModel.EquipProto>()
                .Map(dest => dest.Acc, source => source.getAcc())
                .Map(dest => dest.Avoid, source => source.getAvoid())
                .Map(dest => dest.Dex, source => source.getDex())
                .Map(dest => dest.Hands, source => source.getHands())
                .Map(dest => dest.Hp, source => source.getHp())
                .Map(dest => dest.Int, source => source.getInt())
                .Map(dest => dest.Jump, source => source.getJump())
                .Map(dest => dest.Vicious, source => source.getVicious())
                .Map(dest => dest.Luk, source => source.getLuk())
                .Map(dest => dest.Matk, source => source.getMatk())
                .Map(dest => dest.Mdef, source => source.getMdef())
                .Map(dest => dest.Mp, source => source.getMp())
                .Map(dest => dest.Speed, source => source.getSpeed())
                .Map(dest => dest.Str, source => source.getStr())
                .Map(dest => dest.Watk, source => source.getWatk())
                .Map(dest => dest.Wdef, source => source.getWdef())
                .Map(dest => dest.EmptySlot, source => source.EmptySlot)
                .Map(dest => dest.SuccessSlot, source => source.SuccessSlot)
                .Map(dest => dest.FailSlot, source => source.FailSlot)
                .Map(dest => dest.Itemlevel, source => source.getItemLevel())
                .Map(dest => dest.Itemexp, source => source.getItemExp())
                .Map(dest => dest.HasSkill, source => source.HasSkill);
            #endregion 

            config.NewConfig<ProtoModel.SkillMacroProto, SkillMacro>()
                .ConstructUsing(x => new SkillMacro(x.Skill1, x.Skill1, x.Skill3, x.Name, x.Shout, x.Position));

            config.NewConfig<SkillMacro, ProtoModel.SkillMacroProto>();

            config.NewConfig<ProtoModel.FameLogRecordProto, FameLogObject>();
            config.NewConfig<FameLogObject, ProtoModel.FameLogRecordProto>();

            config.NewConfig<ProtoModel.BuddyProto, BuddyCharacter>();
            config.NewConfig<BuddyCharacter, ProtoModel.BuddyProto>();

            config.NewConfig<PlayerCoolDownValueHolder, ProtoModel.CoolDownProto>()
                .Map(dest => dest.SkillId, source => source.skillId)
                .Map(dest => dest.StartTime, source => source.startTime)
                .Map(dest => dest.Length, source => source.length);

            config.NewConfig<ProtoModel.DropItemProto, DropEntry>()
                .MapWith(src => MapDrop(src));

            config.NewConfig<ProtoModel.NoteProto, NoteObject>();

            config.NewConfig<ProtoModel.ShopProto, Shop>()
                .ConstructUsing(src => new Shop(src.ShopId, src.NpcId, src.Items.Adapt<List<ShopItem>>()));
            config.NewConfig<ProtoModel.ShopItemProto, ShopItem>()
                .ConstructUsing(src => new ShopItem((short)src.Buyable, src.ItemId, src.Price, src.Pitch));

            config.NewConfig<ProtoModel.GiftProto, GiftModel>();
            config.NewConfig<ProtoModel.SpecialCashItemProto, SpecialCashItem>()
                .ConstructUsing(src => new SpecialCashItem(src.Sn, src.Modifier, (byte)src.Info));

            config.NewConfig<ProtoModel.TeamMemberProto, TeamMember>()
                .Map(dest => dest.JobId, src => src.Job);

            config.NewConfig<ProtoModel.GuildMemberProto, GuildMember>();

            config.NewConfig<ProtoModel.NewYearCardProto, NewYearCardObject>();

            config.NewConfig<PlayerShopItem, ProtoModel.PlayerShopItemProto>()
                .Map(dest => dest.Bundles, src => src.getBundles())
                .Map(dest => dest.Price, src => src.getPrice())
                .Map(dest => dest.Item, src => src.getItem());

            config.NewConfig<ProtoModel.PlayerShopItemProto, PlayerShopItem>()
                .ConstructUsing(src => new PlayerShopItem(src.Item.Adapt<Item>(), (short)src.Bundles, src.Price));

            config.NewConfig<ProtoModel.RemoteHiredMerchantProto, RemoteHiredMerchantData>();
            config.NewConfig<ProtoModel.OwlSearchResultItemProto, OwlSearchResultItem>();
            config.NewConfig<ProtoService.OwlSearchResponse, OwlSearchResult>();

            config.NewConfig<ProtoModel.GachaponPoolProto, GachaponDataObject>();
            config.NewConfig<ProtoModel.GachaponPoolChanceProto, GachaponPoolLevelChanceDataObject>();
            config.NewConfig<ProtoModel.GachaponPoolItemProto, GachaponPoolItemDataObject>();

            config.NewConfig<ProtoModel.PlayerNPCEquipProto, PlayerNpcEquipObject>()
                .Map(dest => dest.EquipId, src => src.ItemId)
                .Map(dest => dest.EquipPos, src => src.Position);

            config.NewConfig<PlayerNpcEquipObject, ProtoModel.PlayerNPCEquipProto>()
                .Map(dest => dest.ItemId, src => src.EquipId)
                .Map(dest => dest.Position, src => src.EquipPos);

            config.NewConfig<ProtoModel.PlayerNPCProto, PlayerNpc>()
                .Map(dest => dest.NpcId, src => src.ScriptId)
                .AfterMapping((src, dest) =>
                {
                    dest.setObjectId(dest.Id);
                    dest.setPosition(new Point(dest.X, dest.Cy));
                });

            config.NewConfig<PlayerNpc, ProtoModel.PlayerNPCProto>()
                .Map(dest => dest.ScriptId, src => src.NpcId);

            config.NewConfig<ProtoModel.DueyPackageProto, DueyPackageObject>();
        }

        public static int[] TranslateArray(string str)
        {
            return str.Split(",").Select(int.Parse).ToArray();
        }

        public static sbyte GetInventoryType(Item src)
        {
            return src.Store is AbstractInventory inv
                        ? (sbyte)inv.getType()
                        : (sbyte)src.getInventoryType();
        }

        public static Item? MapItem(ProtoModel.ItemProto src)
        {
            if (src == null)
                return null;

            var itemTemplate = ItemInformationProvider.getInstance().GetItemTemplate(src.Itemid);
            if (itemTemplate == null)
            {
                // 能被写进包里的一定有模板；缺了说明数据本身坏了，静默返回 null 只会让封包
                // 长度与实际条目数对不上（客户端读串位），所以直接抛
                throw new BusinessResException($"ItemId={src.Itemid} 资源未找到，无法生成物品（UniqueId={src.UniqueId}）");
            }

            Item dest;
            if (itemTemplate is EquipTemplate && src.EquipInfo != null)
            {
                dest = src.Adapt<Equip>();
            }

            else if (itemTemplate is PetItemTemplate && src.PetInfo != null)
            {
                dest = src.Adapt<Pet>();
            }
            else
            {
                // 商城买下的物品中心服只存 SN，这里才第一次生成真物品。
                // UniqueId 必须沿用 proto 里那个：它就是客户端的 cashId，
                // 0x68 靠它从现金仓里删掉对应条目
                dest = ItemInformationProvider.getInstance().GenerateVirtualItemById(src.Itemid, src.Quantity, uniqueId: src.UniqueId);
                dest.setPosition((short)src.Position);
            }
            SetItemCommon(src, dest);
            return dest;
        }

        static void SetItemCommon(ProtoModel.ItemProto src, Item dest)
        {
            dest.setOwner(src.Owner);
            dest.Flag = (short)src.Flag;
            dest.setExpiration(src.Expiration);
            dest.setGiftFrom(src.GiftFrom);
            dest.Properties = src.Properties;
            dest.LockExpiration = src.LockExpiration;
            dest.setSN(src.Sn);
        }

        public static DropEntry MapDrop(ProtoModel.DropItemProto src)
        {
            if (src.Type == (int)DropFromType.ReactorDrop)
                return DropEntry.ReactorDrop(src.DropperId, src.ItemId, src.Chance, (short)src.QuestId);
            if (src.Type == (int)DropFromType.MonsterDrop)
                return DropEntry.MobDrop(src.DropperId, src.ItemId, src.Chance, src.MinCount, src.MaxCount, (short)src.QuestId);
            if (src.Type == (int)DropFromType.GlobalDrop)
                return DropEntry.Global(src.DropperId, src.ItemId, src.Chance, src.MinCount, src.MaxCount, (short)src.QuestId);
            throw new BusinessFatalException("不支持的掉落类型");
        }

        public static MapField<int, int> MapMapField(Dictionary<int, int> src)
        {
            var mapField = new MapField<int, int>();
            if (src == null) return mapField;

            foreach (var kvp in src)
            {
                mapField.Add(kvp.Key, kvp.Value);
            }
            return mapField;
        }
    }
}
