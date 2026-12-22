using Application.Resources.Messages;

namespace Application.Core.Game.Commands.Gm2;

public class ClearSlotCommand : CommandBase
{
    public ClearSlotCommand() : base(2, "clearslot")
    {
    }

    public override async Task Execute(IChannelClient c, string[] paramsValue)
    {
        var player = c.OnlinedCharacter;
        if (paramsValue.Length < 1)
        {
            await player.Yellow(ClientMessage.ClearSlotCommand_Syntax);
            return;
        }

        string type = paramsValue[0];
        switch (type)
        {
            case "all":
                await RemovePlayerSlot(c, InventoryType.EQUIP);
                await RemovePlayerSlot(c, InventoryType.USE);
                await RemovePlayerSlot(c, InventoryType.ETC);
                await RemovePlayerSlot(c, InventoryType.SETUP);
                await RemovePlayerSlot(c, InventoryType.CASH);
                await player.Yellow(ClientMessage.ClearSlotCommand_AllCleared);
                break;
            case "equip":
                await RemovePlayerSlot(c, InventoryType.EQUIP);
                await player.Yellow(ClientMessage.ClearSlotCommand_EquipCleared);
                break;
            case "use":
                await RemovePlayerSlot(c, InventoryType.USE);
                await player.Yellow(ClientMessage.ClearSlotCommand_ConsumeCleared);
                break;
            case "setup":
                await RemovePlayerSlot(c, InventoryType.SETUP);
                await player.Yellow(ClientMessage.ClearSlotCommand_InstallCleared);
                break;
            case "etc":
                await RemovePlayerSlot(c, InventoryType.ETC);
                await player.Yellow(ClientMessage.ClearSlotCommand_EtcCleared);
                break;
            case "cash":
                await RemovePlayerSlot(c, InventoryType.CASH);
                await player.Yellow(ClientMessage.ClearSlotCommand_CashCleared);
                break;
            default:
                await player.Yellow(ClientMessage.ClearSlotCommand_Syntax);
                break;
        }
    }

    private async Task RemovePlayerSlot(IChannelClient c, InventoryType type)
    {
        await c.OnlinedCharacter.Bag.RemoveFromInventory(type, updateTick: false);
    }
}
