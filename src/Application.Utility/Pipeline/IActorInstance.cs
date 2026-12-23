namespace Application.Utility.Pipeline
{

    public interface IActorInstance<TContext> where TContext: IActorInstance<TContext>
    {
        CommandLoop<TContext> CommandLoop { get; }
        string InstanceName { get; }
        Task Send(ICommand command);

        Task Send(Func<TContext, Task> action);
        Task Send(Action<TContext> action);

        /// <summary>投递命令，不等待完成。用于后代→祖先/同辈，或不需要结果。</summary>
        void Post(ICommand command);
        void Post(Func<TContext, Task> action);
        void Post(Action<TContext> action);
    }
}
