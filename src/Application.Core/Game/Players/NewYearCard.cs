using Application.Core.Models;
using System.Collections.Concurrent;

namespace Application.Core.Game.Players
{
    public partial class Player
    {
        private ConcurrentDictionary<int, NewYearCardObject> newyears = new();

        public HashSet<NewYearCardObject> getReceivedNewYearRecords()
        {
            return newyears.Values.Where(x => x.Received).ToHashSet();
        }

        public void addNewYearRecord(NewYearCardObject newyear)
        {
            newyears[newyear.Id] = newyear;
        }

        public void RemoveNewYearRecord(int id)
        {
            newyears.TryRemove(id, out _);
        }

        /// <summary>
        /// 丢弃新年卡。内部走一元 RPC，失败只记日志（调用方不关心结果，界面由响应刷新）。
        /// </summary>
        public void DiscardNewYearRecord(bool isSender)
        {
            _ = DiscardNewYearRecordAsync(isSender);
        }

        async Task DiscardNewYearRecordAsync(bool isSender)
        {
            try
            {
                await Client.CurrentServer.NodeService.NewYearCardService.DiscardNewYearCard(this, isSender);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "丢弃新年卡失败 ChrId={CharacterId} IsSender={IsSender}", Id, isSender);
            }
        }
    }
}
