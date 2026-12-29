/*
 This file is part of the OdinMS Maple Story Server
 Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
 Matthias Butz <matze@odinms.de>
 Jan Christian Meyer <vimes@odinms.de>

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU Affero General Public License as
 published by the Free Software Foundation version 3 as published by
 the Free Software Foundation. You may not use, modify or distribute
 this program under any other version of the GNU Affero General Public
 License.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU Affero General Public License for more details.

 You should have received a copy of the GNU Affero General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */


using Application.Core.Channel.DataProviders;
using Application.Core.Server.quest;
using client.inventory.manipulator;
using tools;
using static Application.Templates.Quest.QuestAct;

namespace Application.Core.Server.quest.actions;

/**
 * @author Tyler (Twdtwd)
 * @author Ronan
 */
public class ItemAction : AbstractQuestAction
{
    List<ItemData> items = new();

    public ItemAction(Quest quest, ActItem[] data) : base(QuestActionType.ITEM, quest)
    {
        items.AddRange(data.Select(x => new ItemData(x.ItemID, x.Count, x.Prop, x.Job, x.Gender, x.Period)));
    }

    public override async Task run(Player chr, int? extSelection)
    {
        List<ItemData> takeItem = new();
        List<ItemData> giveItem = new();

        int props = 0, rndProps = 0, accProps = 0;
        foreach (ItemData item in items)
        {
            if (item.getProp() != null && item.getProp() != -1 && canGetItem(item, chr))
            {
                props += item.getProp()!.Value;
            }
        }

        int extNum = 0;
        if (props > 0)
        {
            rndProps = Randomizer.nextInt(props);
        }
        foreach (ItemData iEntry in items)
        {
            if (!canGetItem(iEntry, chr))
            {
                continue;
            }

            if (iEntry.getProp() != null)
            {
                if (iEntry.getProp() == -1)
                {
                    if (extSelection != extNum++)
                    {
                        continue;
                    }
                }
                else
                {
                    accProps += iEntry.getProp()!.Value;

                    if (accProps <= rndProps)
                    {
                        continue;
                    }
                    else
                    {
                        accProps = int.MinValue;
                    }
                }
            }

            if (iEntry.getCount() < 0)
            { // Remove Item
                takeItem.Add(iEntry);
            }
            else
            {                    // Give Item
                giveItem.Add(iEntry);
            }
        }

        // must take all needed items before giving others

        foreach (ItemData iEntry in takeItem)
        {
            int itemid = iEntry.getId(), count = iEntry.getCount();

            InventoryType type = ItemConstants.getInventoryType(itemid);
            int quantity = count * -1; // Invert
            if (type.Equals(InventoryType.EQUIP))
            {
                if (chr.getInventory(type).countById(itemid) < quantity)
                {
                    // Not enough in the equip inventoty, so check Equipped...
                    if (chr.getInventory(InventoryType.EQUIPPED).countById(itemid) > quantity)
                    {
                        // Found it equipped, so change the type to equipped.
                        type = InventoryType.EQUIPPED;
                    }
                }
            }

            await InventoryManipulator.removeById(chr.Client, type, itemid, quantity, true, false);
            await chr.SendPacket(PacketCreator.getShowItemGain(itemid, (short)count, true));
        }

        foreach (ItemData iEntry in giveItem)
        {
            int itemid = iEntry.getId(), count = iEntry.getCount(), period = iEntry.getPeriod();    // thanks Vcoc for noticing quest milestone item not getting removed from inventory after a while

            await chr.GainItem(itemid, (short)count, true, GainItemShow.ShowInChat, expires: (long)TimeSpan.FromMinutes(period).TotalMilliseconds);
        }
    }

    public override async Task<bool> check(Player chr, int? extSelection)
    {
        List<ItemQuantity> gainList = new();
        List<ItemQuantity> selectList = new();
        List<ItemQuantity> randomList = new();

        List<int> allSlotUsed = new(5);
        for (byte i = 0; i < 5; i++)
        {
            allSlotUsed.Add(0);
        }

        foreach (ItemData item in items)
        {
            if (!canGetItem(item, chr))
            {
                continue;
            }

            InventoryType type = ItemConstants.getInventoryType(item.getId());
            if (item.getProp() != null)
            {
                if (item.getProp() < 0)
                {
                    selectList.Add(new(item.getId(), item.getCount()));
                }
                else
                {
                    randomList.Add(new(item.getId(), item.getCount()));
                }

            }
            else
            {
                // Make sure they can hold the item
                gainList.Add(new(item.getId(), item.getCount()));

                if (item.getCount() < 0)
                {
                    // Make sure they actually have the item.
                    int quantity = item.getCount() * -1;

                    int freeSlotCount = chr.GetInventory(type).freeSlotCountById(item.getId(), quantity);
                    if (freeSlotCount == -1)
                    {
                        if (type.Equals(InventoryType.EQUIP) && chr.getInventory(InventoryType.EQUIPPED).countById(item.getId()) > quantity)
                        {
                            continue;
                        }

                        await announceInventoryLimit(Collections.singletonList(item.getId()), chr);
                        return false;
                    }
                    else
                    {
                        int idx = type.getType() - 1;   // more slots available from the given items!
                        allSlotUsed[idx] -= freeSlotCount;
                    }
                }
            }
        }

        if (randomList.Count > 0)
        {
            int result;
            var c = chr.getClient();

            List<int> rndUsed = new(5);
            for (byte i = 0; i < 5; i++)
            {
                rndUsed.Add(allSlotUsed.get(i));
            }

            foreach (var it in randomList)
            {
                int idx = (sbyte)ItemConstants.getInventoryType(it.ItemId) - 1;

                result = InventoryManipulator.checkSpaceProgressively(c, it.ItemId, it.Quantity, "", rndUsed.get(idx), false);
                if (result % 2 == 0)
                {
                    await announceInventoryLimit(Collections.singletonList(it.ItemId), chr);
                    return false;
                }

                allSlotUsed[idx] = Math.Max(allSlotUsed[idx], result >> 1);
            }
        }

        if (selectList.Count > 0)
        {
            var selected = selectList.get(extSelection ?? 0);
            gainList.Add(selected);
        }

        if (!await canHold(chr, gainList))
        {
            List<int> gainItemids = new();
            foreach (var it in gainList)
            {
                gainItemids.Add(it.ItemId);
            }

            await announceInventoryLimit(gainItemids, chr);
            return false;
        }
        return true;
    }

    private async Task announceInventoryLimit(List<int> itemids, Player chr)
    {
        if (!chr.canHoldUniques(itemids))
        {
            await chr.dropMessage(1, "Please check if you already have a similar one-of-a-kind item in your inventory.");
            return;
        }

        await chr.dropMessage(1, "Please check if you have enough space in your inventory.");
    }

    private async Task<bool> canHold(Player chr, List<ItemQuantity> gainList)
    {
        List<int> toAddItemids = new();
        List<int> toAddQuantity = new();
        List<int> toRemoveItemids = new();
        List<int> toRemoveQuantity = new();

        foreach (var it in gainList)
        {
            if (it.Quantity > 0)
            {
                toAddItemids.Add(it.ItemId);
                toAddQuantity.Add(it.Quantity);
            }
            else
            {
                toRemoveItemids.Add(it.ItemId);
                toRemoveQuantity.Add(-1 * it.Quantity);
            }
        }

        // thanks onechord for noticing quests unnecessarily giving out "full inventory" from quests that also takes items from players
        return await chr.getAbstractPlayerInteraction().canHoldAllAfterRemoving(toAddItemids, toAddQuantity, toRemoveItemids, toRemoveQuantity);
    }

    private bool canGetItem(ItemData item, Player chr)
    {
        if (item.getGender() != 2 && item.getGender() != chr.getGender())
        {
            return false;
        }

        if (item.getJob() > 0)
        {
            List<int> code = getJobBy5ByteEncoding(item.getJob());
            bool jobFound = false;
            foreach (int codec in code)
            {
                if (codec / 100 == chr.getJob().getId() / 100)
                {
                    jobFound = true;
                    break;
                }
            }
            return jobFound;
        }

        return true;
    }

    public async Task<bool> restoreLostItem(Player chr, int itemid)
    {
        if (!ItemInformationProvider.getInstance().isQuestItem(itemid))
        {
            return false;
        }

        // thanks danielktran (MapleHeroesD)
        foreach (ItemData item in items)
        {
            if (item.getId() == itemid)
            {
                int missingQty = item.getCount() - chr.getItemQuantity(itemid);
                if (missingQty > 0)
                {
                    if (!chr.canHold(itemid, missingQty))
                    {
                        await chr.dropMessage(1, "Please check if you have enough space in your inventory.");
                        return false;
                    }

                    await chr.GainItem(itemid, (short)missingQty);
                    log.Debug("Chr {CharacterId} obtained {ItemId}x {ItemQuantility} from questId {QuestId}", chr.getId(), itemid, missingQty, questID);
                }
                return true;
            }
        }

        return false;
    }

    private class ItemData
    {
        public int id, count, job, gender, period;
        private int? prop;

        public ItemData(int id, int count, int? prop, int job, int gender, int period)
        {
            this.id = id;
            this.count = count;
            this.prop = prop;
            this.job = job;
            this.gender = gender;
            this.period = period;
        }

        public int getId()
        {
            return id;
        }

        public int getCount()
        {
            return count;
        }

        public int? getProp()
        {
            return prop;
        }

        public int getJob()
        {
            return job;
        }

        public int getGender()
        {
            return gender;
        }

        public int getPeriod()
        {
            return period;
        }
    }
}
