using Application.Core.Game.Maps;

namespace Application.Core.Gameplay.Plugins.Services
{
    [PluginInvocation(PluginInvocationMode.Broadcast)]
    public interface IPluginMapService : IPluginServiceBase
    {
        void OnMapLoad(IMap map);
        void OnMapUnload(IMap map);
    }
}
