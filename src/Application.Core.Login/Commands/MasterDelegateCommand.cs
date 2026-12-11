using Application.Utility.Pipeline;

namespace Application.Core.Login.Commands
{

    public class MasterDelegateCommand : ICommand<MasterServer>
    {
        public string? Name { get; }

        public MasterDelegateCommand(Action<MasterServer> func, string? name = null)
        {
            Func = func;
            Name = name ?? func.Method.Name;
        }

        public Action<MasterServer> Func { get; }
        public void Execute(MasterServer ctx)
        {
            Func.Invoke(ctx);
        }
    }

    public class AsyncMasterDelegateCommand : IAsyncCommand<MasterServer>
    {
        public string? Name { get; }

        public AsyncMasterDelegateCommand(Func<MasterServer, Task> func, string? name = null)
        {
            Func = func;
            Name = name ?? func.Method.Name;
        }

        public Func<MasterServer, Task> Func { get; }
        public Task Execute(MasterServer ctx)
        {
            return Func.Invoke(ctx);
        }
    }
}
