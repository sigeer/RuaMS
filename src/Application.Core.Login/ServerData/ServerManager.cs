using Application.Core.EF.SeedData;
using Application.Core.Login.Services;
using Application.Core.Login.Shared;
using Application.EF;
using Application.Utility.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Application.Core.Login.Datas
{
    public class ServerManager : TaskBase
    {
        readonly ILogger<ServerManager> _logger;
        readonly IDbContextFactory<DBContext> _dbContextFactory;
        readonly MasterServer _masterServer;
        private readonly SemaphoreSlim _semaphore = new(1, 1);

        /// <summary>提交请求的合并信号：容量 1，多次请求自然合并成一次提交</summary>
        private readonly SemaphoreSlim _commitSignal = new(0, 1);
        private readonly CancellationTokenSource _commitCts = new();
        private readonly object _commitStateLock = new();
        private Task? _commitLoopTask;
        private volatile bool _commitLoopStopped;

#if DEBUG
        static TimeSpan Period = TimeSpan.FromHours(1);
#else
        static TimeSpan Period = TimeSpan.FromMinutes(5);
#endif
        public ServerManager(ILogger<ServerManager> logger, IDbContextFactory<DBContext> dbContextFactory, MasterServer masterServer)
            : base(nameof(ServerManager), Period, Period)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;

            _masterServer = masterServer;

            _logger = logger;
        }

        public async Task Setup(CancellationToken cancellationToken)
        {
            await SetupDataBase(cancellationToken);

            _masterServer.ServiceProvider.GetRequiredService<InvitationService>().Initialize();
        }

        private async Task SetupDataBase(CancellationToken cancellationToken)
        {
            _logger.LogInformation("初始化数据库...");
            try
            {
                await using var dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                await InitializeDataBase(dbContext, cancellationToken);

                await using var dbTrans = await dbContext.Database.BeginTransactionAsync();
                foreach (var item in _masterServer.ServiceProvider.GetServices<IDataStorage>())
                {
                    await item.InitializeAsync(dbContext);
                }
                await dbTrans.CommitAsync(cancellationToken);
                _logger.LogInformation("初始化数据库>>>成功");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "初始化数据库>>>失败");
                throw;
            }
        }

        private async Task InitializeDataBase(DBContext dbContext, CancellationToken cancellationToken)
        {
            try
            {
                _logger.LogInformation("数据库迁移...");
                Stopwatch sw = new Stopwatch();
                sw.Start();
                await dbContext.Database.MigrateAsync(cancellationToken);

                if (!await dbContext.Accounts.AnyAsync(cancellationToken))
                {
                    dbContext.Accounts.Add(AdminSeedData.Account);
                    await dbContext.SaveChangesAsync(cancellationToken);

                    dbContext.Characters.Add(AdminSeedData.GenerateAdminCharacter());
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                sw.Stop();
                _logger.LogInformation("数据库迁移>>>成功，耗时{StarupCost}秒", sw.Elapsed.TotalSeconds);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "数据库迁移>>>失败");
                throw;
            }
        }

        // 后期会尽量避免直接存放玩家名称，改名直接修改character.name
        //private void ApplyAllNameChanges(DBContext dbContext)
        //{
        //    try
        //    {
        //        List<NameChangePair> changedNames = new();
        //        using var dbTrans = dbContext.Database.BeginTransaction();
        //        var allChanges = dbContext.Namechanges.Where(x => x.CompletionTime == null).ToList();
        //        allChanges.ForEach(x =>
        //        {
        //            bool success = CharacterManager.doNameChange(dbContext, x.Characterid, x.Old, x.New, x.Id);
        //            if (!success)
        //                dbTrans.Rollback();
        //            else
        //            {
        //                dbTrans.Commit();
        //                changedNames.Add(new(x.Old, x.New));
        //            }
        //        });

        //        //log
        //        foreach (var namePair in changedNames)
        //        {
        //            _logger.LogInformation("Name change applied - from: \"{CharacterName}\" to \"{CharacterName}\"", namePair.OldName, namePair.NewName);
        //        }
        //    }
        //    catch (Exception e)
        //    {
        //        _logger.LogWarning(e, "Failed to retrieve list of pending name changes");
        //        throw;
        //    }
        //}

        #region Write

        protected override Task HandleRun()
        {
            // 周期存档也走同一条提交路径：不直接跑事务，避免与后台循环争用信号量
            RequestCommit();
            return Task.CompletedTask;
        }

        /// <summary>
        /// 启动后台提交循环。提交会落 DB、耗时可观，绝不能占用中心服的命令循环。
        /// </summary>
        public void StartCommitLoop()
        {
            lock (_commitStateLock)
            {
                if (_commitLoopTask != null)
                    return;

                _commitLoopStopped = false;
                _commitLoopTask = Task.Run(CommitLoopAsync);
            }
        }

        /// <summary>
        /// 请求一次提交，**不等待落库**。多次请求会被合并成一次提交。
        /// <para>
        /// 需要「落库后才继续」的场景不要用这个再自己等 —— 那会把等待带回调用方线程；
        /// 关服走 <see cref="StopCommitLoopAsync"/> + <see cref="CommitAllImmediately"/>。
        /// </para>
        /// </summary>
        public void RequestCommit()
        {
            if (_commitLoopStopped)
                return;

            try
            {
                _commitSignal.Release();
            }
            catch (SemaphoreFullException)
            {
                // 已经有一个待处理的提交请求，合并掉即可
            }
            catch (ObjectDisposedException)
            {
                // 正在停止
            }
        }

        private async Task CommitLoopAsync()
        {
            var token = _commitCts.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _commitSignal.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // 合并期间进来的请求：信号量容量为 1，这里主动清空多余计数
                while (_commitSignal.CurrentCount > 0)
                {
                    try
                    {
                        await _commitSignal.WaitAsync(0, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                try
                {
                    await CommitAllImmediately().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "后台提交失败");
                }
            }
        }

        /// <summary>停止后台提交循环，并等待在途提交完成</summary>
        public async Task StopCommitLoopAsync()
        {
            Task? loopTask;
            lock (_commitStateLock)
            {
                _commitLoopStopped = true;
                loopTask = _commitLoopTask;
            }

            if (loopTask == null)
                return;

            _commitCts.Cancel();

            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 正常取消
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "停止后台提交循环时出错");
            }
        }

        public async Task CommitAllImmediately()
        {
            if (!await _semaphore.WaitAsync(TimeSpan.FromSeconds(20)))
            {
                _logger.LogInformation("失败：已经有一个保存操作正在进行中");
                return;
            }

            try
            {
                await using var dbContext = await _dbContextFactory.CreateDbContextAsync();
                await using var dbTrans = await dbContext.Database.BeginTransactionAsync();

                foreach (var item in _masterServer.ServiceProvider.GetServices<IDataStorage>())
                {
                    await item.Commit(dbContext);
                }

                await dbTrans.CommitAsync();
            }
            finally
            {
                _semaphore.Release();
            }
        }
        #endregion
    }
}
