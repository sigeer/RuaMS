namespace Application.Core.Game.Maps
{
    public interface IMapObject
    {
        public IMap MapModel { get; }
        string GetName();
        string GetReadableName(IChannelClient c);
        int GetSourceId();
        IMap getMap();
        Point getPosition();
        int getObjectId();
        void setObjectId(int id);
        MapObjectType getType();
        void setPosition(Point position);
        Task sendSpawnData(IChannelClient client);
        Task sendDestroyData(IChannelClient client);

        /// <summary>
        /// 同步挂载：设置所属地图并完成类型自身的同步初始化。
        /// 不发包、不通知插件，可在无玩家的地图加载期间调用。
        /// </summary>
        /// <param name="map"></param>
        void Mount(IMap map);
        Task OnMapObjectEnterFieldBroadcast(Func<IChannelClient, Task>? packetbakery);
        /// <summary>
        /// 从地图移除后
        /// </summary>
        Task OnUnmounted();

        /// <summary>
        /// 地图对象的生命（生成、销毁、移动）广播范围
        /// </summary>
        VisionType LifeScopeLevel { get; }
        /// <summary>
        /// 地图对象的消息广播范围
        /// </summary>
        VisionType MessageScopeLevel { get; }
        bool IsVisibleForPlayer(Player chr);
        bool IsMessageVisibleForPlayer(Player chr);
        VisionType GetVisionTypeForPlayer(Player chr);
        Task BroadcastMap(Packet packet, int exceptCId = -1, VisionType? visionTypeLevel = null);
    }
}
