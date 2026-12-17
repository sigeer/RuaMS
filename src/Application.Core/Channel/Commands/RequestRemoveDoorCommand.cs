using Application.Core.Server.maps;

namespace Application.Core.Channel.Commands
{
    internal class RequestRemoveDoorCommand : IWorldChannelAsyncCommand
    {
        public string Name => nameof(RequestRemoveDoorCommand);
        int _ownerId;
        public RequestRemoveDoorCommand(int ownerId)
        {
            _ownerId = ownerId;
        }

        public Task Execute(WorldChannel ctx)
        {
            return ctx.Node.Transport.SendRemoveDoor(_ownerId);
        }
    }

    public class InvokeRemoveDoorCommand : IWorldChannelAsyncCommand
    {
        public string Name => nameof(InvokeRemoveDoorCommand);
        int _ownerId;
        Door? _expectedDoor;
        public InvokeRemoveDoorCommand(int ownerId)
        {
            _ownerId = ownerId;
        }

        public InvokeRemoveDoorCommand(int ownerId, Door door)
        {
            _ownerId = ownerId;
            _expectedDoor = door;
        }

        public async Task Execute(WorldChannel ctx)
        {
            if (_expectedDoor != null)
            {
                if (ctx.PlayerDoors.TryGetValue(_ownerId, out var currentDoor) && ReferenceEquals(currentDoor, _expectedDoor))
                {
                    ctx.PlayerDoors.Remove(_ownerId);
                }
                await _expectedDoor.Destroy();
                return;
            }

            if (ctx.PlayerDoors.Remove(_ownerId, out var door) && door != null)
            {
                await door.Destroy();
            }
        }
    }
}
