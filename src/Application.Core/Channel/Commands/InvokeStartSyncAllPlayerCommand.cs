namespace Application.Core.Channel.Commands
{
    internal class InvokeStartSyncAllPlayerCommand : IWorldChannelAsyncCommand
    {
        public string Name => nameof(InvokeStartSyncAllPlayerCommand);

        bool _saveDB;

        public InvokeStartSyncAllPlayerCommand(bool saveDB)
        {
            _saveDB = saveDB;
        }

        public Task Execute(WorldChannel ctx)
        {
            List<ProtoModel.PlayerSaveProto> list = [];
            foreach (var player in ctx.getPlayerStorage().getAllCharacters())
            {
                list.Add(ctx.NodeService.DataService.Deserialize(player));
            }

            // 不在这里 await：这是「全服立刻存档」的批量上报，结果不需要回填给命令循环。
            // 而 await 会让频道命令循环阻塞等中心服，一旦中心服某条路径反过来等频道命令就会互锁。
            // 失败必须记日志，否则丢的是整批玩家数据。
            _ = SendSafeAsync(ctx, list);
            return Task.CompletedTask;
        }

        private async Task SendSafeAsync(WorldChannel ctx, List<ProtoModel.PlayerSaveProto> list)
        {
            try
            {
                await ctx.Node.Transport.BatchSyncPlayer(list, _saveDB);
            }
            catch (Exception ex)
            {
                Serilog.Log.Logger.Error(ex, "全服角色同步失败（{Count} 条），这批数据未提交", list.Count);
            }
        }
    }
}
