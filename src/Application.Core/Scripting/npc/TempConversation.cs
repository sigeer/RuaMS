using Application.Core.scripting.Infrastructure;
using Application.Utility.Pipeline;
using scripting.npc;
using System.Threading.Channels;
using tools;

namespace Application.Core.scripting.npc
{
    public class TempConversation : NPCConversationManager
    {
        private TempConversation(IChannelClient c, int npc = NpcId.MAPLE_ADMINISTRATOR) : base(c, npc)
        {
        }


        /// <summary>
        /// 开启一次临时对话并执行 <paramref name="action"/>。
        /// <para>
        /// 对话会等待玩家回包（<c>NPC_TALK_MORE</c>），而回包与调用方通常都在同一条单读者
        /// 命令循环（地图/频道）上执行。若在循环里 await 整个对话，回包命令永远排不上队，
        /// 会形成自锁；因此这里整体脱离命令循环执行，方法本身立即返回。
        /// </para>
        /// <para>
        /// 调用方不应依赖「返回时对话已结束」：需要对话结果的操作应写在 <paramref name="action"/> 内。
        /// 方法本身只负责把对话投递出去，随即返回。
        /// </para>
        /// </summary>
        public static Task CreateScope(IChannelClient c, Func<TempConversation, Task> action, int npc = NpcId.MAPLE_ADMINISTRATOR, bool force = false)
        {
            ActorDetach.Forget(async () =>
            {
                if (force)
                    await c.NPCConversationManager.DisposeAsync();

                else if (c.NPCConversationManager != null)
                {
                    await c.SendPacket(PacketCreator.sendYellowTip("有正在进行的对话，使用!dispose解卡"));
                    return;
                }

                await using var value = new TempConversation(c, npc);
                try
                {
                    c.NPCConversationManager = value;
                    await action(value);
                }
                catch (ConversationInterruptException)
                {
                    // 结束对话
                }
                catch (ChannelClosedException)
                {
                    // 玩家直接关闭对话
                }
                catch (ConversationDiffInstanceException cdiEx)
                {
                    await c.OnlinedCharacter.Pink("你是怎么到这里来的？让我带你离开这里。");
                    Log.Logger.Error(cdiEx, "临时对话失败");
                    await c.OnlinedCharacter.ForcedWarpOut();
                }
                catch (BusinessException be)
                {
                    await c.OnlinedCharacter.Debug(NoticeType.Pink, be.Message);
                    Log.Logger.Error(be, "临时对话失败");
                }
                catch (Exception ex)
                {
                    Log.Logger.Error(ex, "临时对话失败");
                }
            }, nameof(TempConversation));

            return Task.CompletedTask;
        }
    }
}
