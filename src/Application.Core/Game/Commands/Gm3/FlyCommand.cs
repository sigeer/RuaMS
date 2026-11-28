using Application.Core.Channel.Services;

namespace Application.Core.Game.Commands.Gm3;

public class FlyCommand : ParamsCommandBase
{
    readonly AdminService _adminService;
    public FlyCommand(AdminService adminService) : base(["[on|off]"], 3, "fly")
    {
        _adminService = adminService;
        Description = "Enable/disable fly feature.";
    }

    public override async Task Execute(IChannelClient c, string[] paramsValue)
    {
        await _adminService.SetFly(c.OnlinedCharacter, GetParamByIndex(0)?.Equals("on", StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
