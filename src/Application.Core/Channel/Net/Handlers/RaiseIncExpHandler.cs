using Application.Core.Channel.DataProviders;
using client;
using client.inventory;

namespace Application.Core.Channel.Net.Handlers;



/**
 * @author Xari
 * @author Ronan - added concurrency protection and quest progress limit
 */
public class RaiseIncExpHandler : UseItemHandlerBase
{
    protected override bool ConsumeOnUse => true;

    protected override (short slot, int itemId) ReadPacket(InPacket p)
    {
        p.ReadSByte(); // nItemIT
        return (p.readShort(), p.readInt());
    }

    protected override async Task<bool> ApplyItemEffect(Player chr, Item invItem, InPacket p)
    {
        ItemInformationProvider ii = ItemInformationProvider.getInstance();
        var consItem = ii.getQuestConsumablesInfo(invItem.getItemId());
        if (consItem == null)
        {
            return false;
        }

        int infoNumber = consItem.questid;
        Dictionary<int, int> consumables = consItem.items;

        var quest = QuestFactory.Instance.GetInstanceFromInfoNumber(infoNumber);
        if (!chr.getQuest(quest).getStatus().Equals(QuestStatus.Status.STARTED))
        {
            return false;
        }

        int consId = invItem.getItemId();
        if (!consumables.ContainsKey(consId) || !chr.haveItem(consId))
        {
            return false;
        }

        int questid = quest.getId();
        int nextValue = Math.Min(consumables.GetValueOrDefault(consId) + chr.GetQuestProgressInt(questid, infoNumber), consItem.exp * consItem.grade);
        await chr.SetQuestProgress(questid, infoNumber, nextValue);
        return true;
    }
}
