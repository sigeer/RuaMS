using Application.Core.Game.Life;
using Application.Core.Server.life;

namespace Application.Core.Channel.Commands
{
    internal class MobSkillApplyCommand : IWorldChannelAsyncCommand
    {
        public string Name => nameof(MobSkillApplyCommand);
        Monster _mob;
        MobSkill _skill;

        public MobSkillApplyCommand(Monster mob, MobSkill skill)
        {
            _mob = mob;
            _skill = skill;
        }

        public async Task Execute(WorldChannel ctx)
        {
            if (_mob.isAlive())
            {
                await _skill.ApplyTo(_mob);
            }
        }
    }
}
