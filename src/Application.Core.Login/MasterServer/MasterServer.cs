
using Application.Core.Login.Commands;
using Application.Core.Login.Datas;
using Application.Core.Login.Internal;
using Application.Core.Login.Models;
using Application.Core.Login.Modules;
using Application.Core.Login.Net;
using Application.Core.Login.ServerData;
using Application.Core.Login.Servers;
using Application.Core.Login.Services;
using Application.Core.Login.Tasks;
using Application.Resources.Messages;
using Application.Shared.Constants;
using Application.Shared.Login;
using Application.Shared.Message;
using Application.Shared.Servers;
using Application.Utility;
using Application.Utility.Compatible.Atomics;
using Application.Utility.Configs;
using Application.Utility.Pipeline;
using Application.Utility.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;


namespace Application.Core.Login
{
    /// <summary>
    /// 兼顾调度+登录（原先的Server+World），移除大区的概念
    /// </summary>
    public partial class MasterServer : IServerBase<MasterServerTransport>, ISocketServer, IActorInstance<MasterServer>
    {
        public bool IsRunning { get; private set; }
        public bool IsShuttingdown => isShuttingdown;
        public int Id { get; } = 0;
        readonly ILogger<MasterServer> _logger;
        public int Port { get; set; } = 8484;
        public AbstractNettyServer NettyServer { get; }
        /// <summary>
        /// 频道服务器，Key：频道服务器名, node.ServerName
        /// </summary>
        public Dictionary<string, AbstractChannelNodeServer> ChannelNodeList { get; }
        /// <summary>
        /// 频道（一个频道服务器上可能运行多个频道）
        /// </summary>
        public List<RegisteredChannelInfo> Channels { get; }

        public string InstanceName { get; }

        public MasterServerTransport Transport { get; }

        public DateTimeOffset StartupTime { get; private set; }

        private HashSet<int> queuedGuilds = new();

        #region world config
        private float _mobRate;
        public float MobRate
        {
            get => _mobRate;
            set
            {
                if (value <= 0)
                    _mobRate = 1;
                else
                    _mobRate = Math.Min(value, 5);
            }
        }
        public string Name { get; set; }
        public string WhyAmIRecommended { get; set; }
        public int Flag { get; set; }
        public float ExpRate { get; set; }
        public float DropRate { get; set; }
        public float BossDropRate { get; set; }
        public float MesoRate { get; set; }
        public float QuestRate { get; set; }
        public float TravelRate { get; set; }
        public float FishingRate { get; set; }
        public string ServerMessage { get; set; }

        public string EventMessage { get; set; }
        #endregion

        #region Managers
        readonly Lazy<AccountManager> _accountManager;
        public AccountManager AccountManager => _accountManager.Value;

        readonly Lazy<AccountGameManager> _accountGameManager;
        public AccountGameManager AccountGameManager => _accountGameManager.Value;

        readonly Lazy<CharacterManager> _characterManager;
        public CharacterManager CharacterManager => _characterManager.Value;
        readonly Lazy<ServerManager> _serverManager;
        public ServerManager ServerManager => _serverManager.Value;
        readonly Lazy<BuffManager> _buffManager;
        public BuffManager BuffManager => _buffManager.Value;
        readonly Lazy<CashShopDataManager> _cashShopDataManager;
        public CashShopDataManager CashShopDataManager => _cashShopDataManager.Value;
        readonly Lazy<CashShopManager> _cashShopManager;
        public CashShopManager CashShopManager => _cashShopManager.Value;
        readonly Lazy<TeamManager> _teamManager;
        public TeamManager TeamManager => _teamManager.Value;
        readonly Lazy<GuildManager> _guildManager;
        public GuildManager GuildManager => _guildManager.Value;

        readonly Lazy<BuddyManager> _buddyManager;
        public BuddyManager BuddyManager => _buddyManager.Value;

        readonly Lazy<RingManager> _ringManager;
        public RingManager RingManager => _ringManager.Value;
        readonly Lazy<GiftManager> _giftManager;
        public GiftManager GiftManager => _giftManager.Value;

        readonly Lazy<PLifeDataManager> _lazyResourceDataManager;
        public PLifeDataManager ResourceDataManager => _lazyResourceDataManager.Value;
        readonly Lazy<NewYearCardManager> _lazyNewYearCardManager;
        public NewYearCardManager NewYearCardManager => _lazyNewYearCardManager.Value;
        readonly Lazy<PlayerShopManager> _playerShopManager;
        public PlayerShopManager PlayerShopManager => _playerShopManager.Value;

        readonly Lazy<SystemManager> _systemManager;
        public SystemManager SystemManager => _systemManager.Value;
        readonly Lazy<AccountHistoryManager> _accountHistoryManager;
        public AccountHistoryManager AccountHistoryManager => _accountHistoryManager.Value;
        readonly Lazy<AccountBanManager> _accountBanManager;
        public AccountBanManager AccountBanManager => _accountBanManager.Value;

        readonly Lazy<AntiMacroAutobanManager> _antiMacroAutobanManager;
        public AntiMacroAutobanManager AntiMacroAutobanManager => _antiMacroAutobanManager.Value;

        readonly Lazy<CrossServerService> _crossServerService;
        public CrossServerService CrossServerService => _crossServerService.Value;
        readonly Lazy<GachaponManager> _gachaponManager;
        public GachaponManager GachaponManager => _gachaponManager.Value;

        readonly Lazy<RewardManager> _cdkManager;
        public RewardManager RewardManager => _cdkManager.Value;

        readonly Lazy<DueyManager> _dueyManager;
        public DueyManager DueyManager => _dueyManager.Value;
        readonly Lazy<MTSManager> _mtsManager;
        public MTSManager MTSManager => _mtsManager.Value;
        readonly Lazy<IPlayerNPCManager> _playerNPCManager;
        public IPlayerNPCManager PlayerNPCManager => _playerNPCManager.Value;
        readonly Lazy<CreatePlayerService> _createPlayerService;
        public CreatePlayerService CreatePlayerService => _createPlayerService.Value;
        readonly Lazy<ShopManager> _shopManager;
        public ShopManager ShopManager => _shopManager.Value;
        readonly Lazy<DropDataManager> _dropDataManager;
        public DropDataManager DropDataManager => _dropDataManager.Value;
        #endregion

        readonly Lazy<NoteManager> _noteService;
        public NoteManager NoteManager => _noteService.Value;
        public IServiceProvider ServiceProvider { get; }
        readonly Lazy<ChatRoomManager> _chatRoomManager;
        public ChatRoomManager ChatRoomManager => _chatRoomManager.Value;

        readonly Lazy<InvitationManager> _invitationManager;
        public InvitationManager InvitationManager => _invitationManager.Value;

        public List<AbstractMasterModule> Modules { get; private set; }
        public ITimerManager TimerManager { get; private set; } = null!;
        Lazy<MessageDispatcherNew> _messageDispatcher;
        public MessageDispatcherNew MessageDispatcherV => _messageDispatcher.Value;
        public CommandLoop<MasterServer> CommandLoop { get; }
        public bool IsDevRoomAvailable { get; set; }
        public MasterServer(IServiceProvider sp)
        {
            ServiceProvider = sp;
            _logger = ServiceProvider.GetRequiredService<ILogger<MasterServer>>();
            Modules = new();

            ChannelNodeList = new();
            Channels = new();
            StartupTime = DateTimeOffset.UtcNow;
            Transport = new MasterServerTransport(this);
            NettyServer = new NettyLoginServer(this);

            var configuration = ServiceProvider.GetRequiredService<IConfiguration>();
            InstanceName = configuration.GetValue<string>(AppSettingKeys.InstanceName, "中心服务器");

            var serverSection = configuration.GetSection("GameConfig");
            Name = serverSection.GetValue<string>("Name", "RuaMS");
            MobRate = serverSection.GetValue<float>("MobRate", 1);
            ExpRate = serverSection.GetValue<float>("ExpRate", 1);
            MesoRate = serverSection.GetValue<float>("MesoRate", 1);
            DropRate = serverSection.GetValue<float>("DropRate", 1);
            BossDropRate = serverSection.GetValue<float>("BossDropRate", 1);
            TravelRate = serverSection.GetValue<float>("TravelRate", 1);
            FishingRate = serverSection.GetValue<float>("FishingRate", 1);
            QuestRate = serverSection.GetValue<float>("QuestRate", 1);
            EventMessage = serverSection.GetValue<string>("EventMessage", "");
            ServerMessage = serverSection.GetValue<string>("ServerMessage", "");
            WhyAmIRecommended = serverSection.GetValue<string>("WhyAmIRecommended", "");

            _invitationManager = new(() => ServiceProvider.GetRequiredService<InvitationManager>());

            _buddyManager = new(() => ServiceProvider.GetRequiredService<BuddyManager>());
            _serverManager = new(() => ServiceProvider.GetRequiredService<ServerManager>());
            _characterManager = new(() => ServiceProvider.GetRequiredService<CharacterManager>());
            _accountManager = new(() => ServiceProvider.GetRequiredService<AccountManager>());
            _buffManager = new(() => ServiceProvider.GetRequiredService<BuffManager>());
            _cashShopDataManager = new(() => ServiceProvider.GetRequiredService<CashShopDataManager>());
            _cashShopManager = new(() => ServiceProvider.GetRequiredService<CashShopManager>());
            _teamManager = new(() => ServiceProvider.GetRequiredService<TeamManager>());
            _guildManager = new(() => ServiceProvider.GetRequiredService<GuildManager>());
            _chatRoomManager = new(() => ServiceProvider.GetRequiredService<ChatRoomManager>());
            _giftManager = new(() => ServiceProvider.GetRequiredService<GiftManager>());
            _ringManager = new(() => ServiceProvider.GetRequiredService<RingManager>());
            _lazyNewYearCardManager = new(() => ServiceProvider.GetRequiredService<NewYearCardManager>());
            _lazyResourceDataManager = new(() => ServiceProvider.GetRequiredService<PLifeDataManager>());
            _playerShopManager = new(() => ServiceProvider.GetRequiredService<PlayerShopManager>());
            _noteService = new(() => ServiceProvider.GetRequiredService<NoteManager>());
            _systemManager = new(() => ServiceProvider.GetRequiredService<SystemManager>());
            _accountHistoryManager = new(() => ServiceProvider.GetRequiredService<AccountHistoryManager>());
            _accountBanManager = new(() => ServiceProvider.GetRequiredService<AccountBanManager>());
            _antiMacroAutobanManager = new(() => new AntiMacroAutobanManager());
            _crossServerService = new(() => ServiceProvider.GetRequiredService<CrossServerService>());
            _gachaponManager = new(() => ServiceProvider.GetRequiredService<GachaponManager>());
            _cdkManager = new(() => ServiceProvider.GetRequiredService<RewardManager>());
            _dueyManager = new(() => ServiceProvider.GetRequiredService<DueyManager>());
            _mtsManager = new(() => ServiceProvider.GetRequiredService<MTSManager>());
            _playerNPCManager = new(() => ServiceProvider.GetRequiredService<IPlayerNPCManager>());
            _accountGameManager = new(() => ServiceProvider.GetRequiredService<AccountGameManager>());
            _createPlayerService = new(() => ServiceProvider.GetRequiredService<CreatePlayerService>());
            _shopManager = new(() => ServiceProvider.GetRequiredService<ShopManager>());
            _dropDataManager = new(() => ServiceProvider.GetRequiredService<DropDataManager>());

            _messageDispatcher = new(() => new(this));
            CommandLoop = new(this);
        }

        private readonly SemaphoreSlim _semaphore = new(1, 1);
        public async Task CancelShutdown()
        {
            await _semaphore.WaitAsync();
            try
            {
                if (_shutdownDelayCtrl != null)
                {
                    _shutdownDelayCtrl.Cancel();
                    _shutdownDelayCtrl.Dispose();
                    _shutdownDelayCtrl = null;
                }
            }
            finally
            {
                _semaphore.Release();
            }
        }

        CancellationTokenSource? _shutdownDelayCtrl = null;
        public async Task Shutdown(int delaySeconds = -1)
        {
            await _semaphore.WaitAsync();
            try
            {
                if (!IsRunning)
                    return;

                if (IsShuttingdown)
                    return;

                if (_shutdownDelayCtrl != null)
                {
                    _shutdownDelayCtrl.Cancel();
                    _shutdownDelayCtrl.Dispose();
                }
                _shutdownDelayCtrl = new CancellationTokenSource();
                if (delaySeconds <= 0)
                    await ShutdownServer();
                else
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), _shutdownDelayCtrl.Token)
                        .ContinueWith(task => ShutdownServer(), TaskContinuationOptions.OnlyOnRanToCompletion);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        AtomicBoolean isShuttingdown = new AtomicBoolean();

        async Task ShutdownServer()
        {
            if (!IsRunning)
            {
                _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_InActive));
                return;
            }

            if (isShuttingdown)
            {
                _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_Shutingdown));
                return;
            }

            isShuttingdown.Set(true);
            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_StopListenStart));

            await NettyServer.Stop();
            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_StopListenComplete));

            _shutdownTcs = new TaskCompletionSource();

            await Transport.BroadcastShutdown();
            if (ChannelNodeList.Count == 0)
                _shutdownTcs.SetResult();

            await CompleteMasterShutdown();
        }
        TaskCompletionSource _shutdownTcs = new TaskCompletionSource();
        public void OnChannelShutdown(string serverName, bool safe = true)
        {
            _logger.LogInformation("[{ServerName}] 关闭连接", serverName);

            if (serverName != null)
            {
                RemoveChannel(serverName);

                if (ChannelNodeList.Count == 0 && isShuttingdown)
                    _shutdownTcs.SetResult();

                if (!safe)
                    _logger.LogWarning("[{ServerName}] 没有安全的关闭，可能丢失数据", serverName);
            }
        }

        public void RemoveChanelServerNode(AbstractChannelNodeServer? node, bool safe = true)
        {
            var serverName = node?.ServerName;
            if (serverName != null)
            {
                OnChannelShutdown(serverName, safe);
            }
        }

        async Task CompleteMasterShutdown()
        {
            await _shutdownTcs.Task;

            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_AllChannelShutdown));
            foreach (var module in Modules)
            {
                await module.UninstallAsync();
            }

            await InvitationManager.DisposeAsync();

            await TimerManager.Stop();
            await CommandLoop.DisposeAsync();

            // 命令循环已停，不会再产生新的提交请求；先停后台循环，再同步落一次，确保关服不丢数据
            await ServerManager.StopCommitLoopAsync();

            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_SaveUserDataStart));
            await ServerManager.CommitAllImmediately();
            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_SaveUserDataComplete));

            IsRunning = false;
            isShuttingdown.Set(false);
            _shutdownDelayCtrl?.Dispose();
            _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_ShutdownComplete));
        }

        public async Task StartServer(CancellationToken cancellationToken = default)
        {
            try
            {
                Modules = ServiceProvider.GetServices<AbstractMasterModule>().ToList();
                _logger.LogInformation("共安装了{PluginCount}个额外模块", Modules.Count);

                OpcodeConstants.generateOpcodeNames();

                await ServerManager.Setup(cancellationToken);
                foreach (var module in Modules)
                {
                    await module.InitializeAsync();
                }

                _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_Start));
                await NettyServer.Start();
                _logger.LogInformation(ClientMessage.GetDefault(ClientMessage.Server_StartSuccess), "成功", Port);

                CommandLoop.Start();
                // 落库放到独立后台循环：提交要跑事务、耗时可观，不能占命令循环
                ServerManager.StartCommitLoop();

                StartupTime = DateTimeOffset.UtcNow;
                ForceUpdateServerTime();

                await RegisterTask();

                IsRunning = true;
                _logger.LogInformation("已启动，当前服务器时间{ServerCurrentTime}，本地时间{LocalCurrentTime}",
                    DateTimeOffset.FromUnixTimeMilliseconds(getCurrentTime()).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    DateTimeOffset.Now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "启动{Status}", "失败");
                return;
            }
        }


        public int AddChannel(AbstractChannelNodeServer node)
        {
            if (IsRunning && ChannelNodeList.TryAdd(node.ServerName, node))
            {
                var started = Channels.Count;
                foreach (var item in node.ChannelConfigs)
                {
                    Channels.Add(new RegisteredChannelInfo
                    {
                        ServerHost = node.ServerHost,
                        Port = item.Port,
                        ServerName = node.ServerName,
                        MaxSize = item.MaxSize
                    });
                    _logger.LogInformation("已注册服务器[{ChannelServerName}]：频道{Channel}", node.ServerName, Channels.Count);
                }
                return started + 1;
            }
            return -1;
        }

        bool RemoveChannel(string instanceId)
        {
            if (ChannelNodeList.Remove(instanceId, out var channelServer))
            {
                _logger.LogInformation("移除{Type}服务器{ChannelServerName}", channelServer.GetType().Name, instanceId);
                return Channels.RemoveAll(x => x.ServerName == channelServer.ServerName) == channelServer.ChannelConfigs.Count;
            }
            return false;
        }

        public HashSet<AbstractChannelNodeServer> GroupPlayer(IEnumerable<int> cidList)
        {
            var result = new HashSet<AbstractChannelNodeServer>();

            foreach (var cid in cidList)
            {
                var player = CharacterManager.FindPlayerById(cid);
                if (player?.ChannelNode == null)
                    continue;

                result.Add(player.ChannelNode);
            }
            return result;
        }

        public HashSet<AbstractChannelNodeServer> GroupPlayer(IEnumerable<CharacterLiveObject> cList)
        {
            var result = new HashSet<AbstractChannelNodeServer>();

            foreach (var player in cList)
            {
                if (player?.ChannelNode == null)
                    continue;

                result.Add(player.ChannelNode);
            }
            return result;
        }

        public AbstractChannelNodeServer? GetChannelServer(int channelId)
        {
            return ChannelNodeList.GetValueOrDefault(Channels[channelId - 1].ServerName);
        }

        public ChannelConfig? GetChannel(int channelId)
        {
            return Channels.ElementAtOrDefault(channelId - 1);
        }

        public IPEndPoint GetChannelIPEndPoint(int channelId)
        {
            var channel = Channels[channelId - 1];
            return new IPEndPoint(IPAddress.Parse(channel.ServerHost), channel.Port);
        }

        public int GetChannelCapacity(int channelId)
        {
            return (int)(Math.Ceiling(((float)CharacterManager.GetChannelPlayerCount(channelId) / Channels[channelId - 1].MaxSize) * 800));
        }

        public bool IsGuildQueued(int guildId)
        {
            return queuedGuilds.Contains(guildId);
        }

        public void PutGuildQueued(int guildId)
        {
            queuedGuilds.Add(guildId);
        }

        public void RemoveGuildQueued(int guildId)
        {
            queuedGuilds.Remove(guildId);
        }

        public async Task UpdateWorldConfig(ProtoModel.WorldConfig updatePatch)
        {
            // 修改值
            if (updatePatch.MobRate.HasValue)
            {
                MobRate = updatePatch.MobRate.Value;
                updatePatch.MobRate = MobRate;
            }
            if (updatePatch.MesoRate.HasValue)
            {
                MesoRate = updatePatch.MesoRate.Value;
            }
            if (updatePatch.ExpRate.HasValue)
            {
                ExpRate = updatePatch.ExpRate.Value;
            }
            if (updatePatch.DropRate.HasValue)
            {
                DropRate = updatePatch.DropRate.Value;
            }
            if (updatePatch.BossDropRate.HasValue)
            {
                BossDropRate = updatePatch.BossDropRate.Value;
            }
            if (updatePatch.TravelRate.HasValue)
            {
                TravelRate = updatePatch.TravelRate.Value;
            }
            if (updatePatch.FishingRate.HasValue)
            {
                FishingRate = updatePatch.FishingRate.Value;
            }
            if (updatePatch.ServerMessage != null)
            {
                ServerMessage = updatePatch.ServerMessage;
            }
            // 通知频道服务器更新
            await Transport.BroadcastMessageN(ChannelRecvCode.OnWorldConfigUpdate, updatePatch);
        }

        private async Task RegisterTask()
        {
            _logger.LogInformation("定时任务加载中...");
            var timeLeft = TimeUtils.GetTimeLeftForNextHour();
            TimerManager = await TimerManagerFactory.InitializeAsync(TaskEngine.Quartz, InstanceName);

            await TimerManager.register(new NamedRunnable("ServerTimeUpdate", () => UpdateServerTime(YamlConfig.config.server.MOB_STATUS_MONITOR_PROC)), YamlConfig.config.server.MOB_STATUS_MONITOR_PROC);
            await TimerManager.register(new NamedRunnable("ServerTimeForceUpdate", ForceUpdateServerTime), YamlConfig.config.server.PURGING_INTERVAL);

            await TimerManager.RegisterAsync(new FuncAsyncRunnable("DisconnectIdlesOnLoginState", DisconnectIdlesOnLoginState), TimeSpan.FromMinutes(5));

            await TimerManager.register(new LoginCoordinatorTask(this), TimeSpan.FromHours(1), timeLeft);
            await TimerManager.register(new LoginStorageTask(this), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));
            await TimerManager.register(ServiceProvider.GetRequiredService<DueyFredrickTask>(), TimeSpan.FromHours(1), timeLeft);
            await TimerManager.register(ServiceProvider.GetRequiredService<RankingLoginTask>(), YamlConfig.config.server.RANKING_INTERVAL, (long)timeLeft.TotalMilliseconds);
            await TimerManager.register(ServiceProvider.GetRequiredService<RankingCommandTask>(), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

            await InvitationManager.Register(TimerManager);
            await ServerManager.Register(TimerManager);

            await TimerManager.register(new NamedRunnable("NewYearCardNotify", async () =>
            {
                await NewYearCardManager.NotifyNewYearCard();
            }), TimeSpan.FromHours(1), timeLeft);
            foreach (var module in Modules)
            {
                await module.RegisterTask(TimerManager);
            }
            _logger.LogInformation("定时任务加载完成");
        }

        public bool IsWorldCapacityFull()
        {
            return GetWorldCapacityStatus() == 2;
        }

        public int GetWorldCapacityStatus()
        {
            int worldCap = ChannelNodeList.Sum(x => x.Value.ChannelConfigs.Sum(y => y.MaxSize));
            int num = CharacterManager.GetOnlinedPlayerCount();

            int status;
            if (num >= worldCap)
            {
                status = 2;
            }
            else if (num >= worldCap * 0.8)
            {
                // More than 80 percent o___o
                status = 1;
            }
            else
            {
                status = 0;
            }

            return status;
        }

        private AtomicLong currentTime = new AtomicLong(0);
        private long serverCurrentTime = 0;
        public int getCurrentTimestamp()
        {
            return (int)(getCurrentTime() - StartupTime.ToUnixTimeMilliseconds());
        }

        public long getCurrentTime()
        {
            return serverCurrentTime;
        }
        public DateTimeOffset GetCurrentTimeDateTimeOffset()
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(getCurrentTime());
        }
        public void UpdateServerTime(long detal)
        {
            serverCurrentTime = currentTime.addAndGet(detal);
        }

        public void ForceUpdateServerTime()
        {
            var forceTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            serverCurrentTime = forceTime;
            currentTime.set(forceTime);
        }

        public ProtoModel.ServerStateProto GetServerStats()
        {
            return new ProtoModel.ServerStateProto { IsDevRoomAvailable = IsDevRoomAvailable };
        }

        public Task Send(ICommand command) => CommandLoop.Register(command);

        public Task Send(Func<MasterServer, Task> action) => CommandLoop.Register(new AsyncMasterDelegateCommand(action));

        public Task Send(Action<MasterServer> action) => CommandLoop.Register(new MasterDelegateCommand(action));

        public void Post(ICommand command) => CommandLoop.Post(command);

        public void Post(Func<MasterServer, Task> action) => CommandLoop.Post(new AsyncMasterDelegateCommand(action));

        public void Post(Action<MasterServer> action) => CommandLoop.Post(new MasterDelegateCommand(action));

        /// <summary>
        /// 投递异步命令并指定追踪名称。
        /// <para>
        /// 这个重载必须存在，不能只留泛型版本：<c>Send(ctx =&gt; ctx.Foo(), name)</c> 里 <c>Foo</c>
        /// 返回 <c>Task</c> 时，编译器会选中 <c>Send&lt;T&gt;(Func&lt;MasterServer, Task&lt;T&gt;&gt;, string?)</c>
        /// 并令 T = Task，得到 <c>Task&lt;Task&gt;</c>；调用方 await 到的只是外层，
        /// 真正的命令在它内部第一个 await 处就"完成"了，后续逻辑仍在跑而调用方已经往下走。
        /// </para>
        /// </summary>
        public Task Send(Func<MasterServer, Task> action, string? name) => CommandLoop.Register(new AsyncMasterDelegateCommand(action, name));

        /// <summary>投递同步命令并指定追踪名称（同理，避免落到 <c>Send&lt;T&gt;</c> 上）</summary>
        public Task Send(Action<MasterServer> action, string? name) => CommandLoop.Register(new MasterDelegateCommand(action, name));

        /// <summary>
        /// 投递一个带返回值的异步命令并在命令循环内执行，用于 gRPC 等需要回值的入口。
        /// <para>
        /// 注意：命令内部不能再调用任何 <c>Send</c>（单读者会自锁），会抛 <see cref="InvalidOperationException"/>。
        /// </para>
        /// </summary>
        public Task<T> Send<T>(Func<MasterServer, Task<T>> action, string? name = null) => CommandLoop.Register(action, name);

        /// <summary>投递一个带返回值的同步命令并在命令循环内执行</summary>
        public Task<T> Send<T>(Func<MasterServer, T> action, string? name = null) => CommandLoop.Register(action, name);

        /// <summary>
        /// 处理测谎惩罚。由 AntiMacroNotifyHandler 和 LocalChannelServerTransport 直接调用。
        /// </summary>
        public async Task ProcessAntiMacroPenalty(ProtoModel.AntiMacroNotifyMessageProto message)
        {
            var victim = CharacterManager.FindPlayerById(message.VictimId);
            if (victim == null)
                return;

            if (!message.Passed)
            {
                int failedCount = AntiMacroAutobanManager.AddPoint(message.VictimId);

                if (failedCount >= 2)
                {
                    await AccountBanManager.BanAccount(
                        ServerConstants.SystemCId,
                        victim!.Character.AccountId,
                        DateTimeOffset.MaxValue,
                        (int)BanLevel.All,
                        (int)BanReason.HACK,
                        message.Reason);
                }

                if (victim.Channel <= 0)
                {
                    // TODO: 目标在商城时，会被退出商城的保存覆盖
                    victim.Character.Meso -= Math.Min(victim.Character.Meso, 5000);
                }
            }

            await Transport.SendMessageN(ChannelRecvCode.AntiMacroNotify,
                message, [message.VictimId, message.ReporterId]);
        }
    }
}
