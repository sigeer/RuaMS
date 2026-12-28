using client.inventory;
using System.Diagnostics.CodeAnalysis;
using tools;

namespace Application.Core.Channel.Net.Handlers
{
    public abstract class UseItemHandlerBase : ChannelHandlerBase
    {
        /// <summary>
        /// 活着才能使用
        /// </summary>
        protected virtual bool CheckAlive => true;
        /// <summary>
        /// 消耗可充能道具时是否允许数量归零
        /// </summary>
        protected virtual bool ConsumeOnUse => false;
        /// <summary>
        /// 使用道具后同步背包时，写入 INVENTORY_OPERATION 包首字节的 updateTick。
        /// true：清除客户端独占请求门闩并刷新冷却时间戳；
        /// false：保持客户端门闩和时间戳不变。
        /// </summary>
        protected virtual bool UpdateTickOnUse => false;
        public override bool ValidateState(IChannelClient c)
        {
            return base.ValidateState(c) && (!CheckAlive || c.OnlinedCharacter.isAlive());
        }
        protected bool TryGetItem(Player chr, short slot, int itemId, int useCount, [MaybeNullWhen(false)] out Item invItem)
        {
            var invType = ItemConstants.getInventoryType(itemId);
            invItem = chr.getInventory(invType).getItem(slot);
            if (invItem == null
                || invItem.getItemId() != itemId
                || invItem.getQuantity() < useCount)
            {
                invItem = null;
                return false;
            }

            return true;
        }

        protected virtual (short slot, int itemId) ReadPacket(InPacket p)
        {
            // update_time;
            p.readInt();
            return (p.readShort(), p.readInt());
        }

        public override async Task HandlePacket(InPacket p, IChannelClient c)
        {
            var (slot, itemId) = ReadPacket(p);

            await c.tryacquireClient();
            try
            {
                var chr = c.OnlinedCharacter;

                if (!TryGetItem(chr, slot, itemId, 1, out var slotItem))
                {
                    await c.SendPacket(PacketCreator.enableActions());
                    return;
                }

                await chr.Bag.TryUseItem(slotItem, () => ApplyItemEffect(chr, slotItem, p), 1, updateTick: UpdateTickOnUse, consume: ConsumeOnUse);
            }
            finally
            {
                c.releaseClient();
            }

            await c.SendPacket(PacketCreator.enableActions());
        }

        /// <summary>
        /// 执行道具效果，返回是否消耗道具。
        /// <paramref name="p"/> 的位置在 <see cref="ReadPacket"/> 之后，子类可继续读取请求包尾部的附加字段（如捕怪的目标 oid）。
        /// </summary>
        protected abstract Task<bool> ApplyItemEffect(Player chr, Item invItem, InPacket p);
    }
}
