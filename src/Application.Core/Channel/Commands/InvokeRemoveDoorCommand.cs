using Application.Core.Server.maps;

namespace Application.Core.Channel.Commands;

public class InvokeRemoveDoorCommand : IWorldChannelAsyncCommand
{
    public string Name => nameof(InvokeRemoveDoorCommand);
    readonly Door _expectedDoor;

    public InvokeRemoveDoorCommand(Door door)
    {
        _expectedDoor = door;
    }

    public async Task Execute(WorldChannel ctx)
    {
        await _expectedDoor.Destroy();
    }
}
