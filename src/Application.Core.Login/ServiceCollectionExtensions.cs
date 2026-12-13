using Application.Core.Login.Client;
using Application.Core.Login.Datas;
using Application.Core.Login.Internal;
using Application.Core.Login.Mappers;
using Application.Core.Login.Models.Invitations;
using Application.Core.Login.Modules;
using Application.Core.Login.Net;
using Application.Core.Login.ServerData;
using Application.Core.Login.ServerData.ExpeditionBossLog;
using Application.Core.Login.Services;
using Application.Core.Login.Session;
using Application.Core.Login.Shared;
using Application.Core.Login.Tasks;
using Application.EF;
using Application.Protos;
using Application.Shared.Servers;
using Application.Utility;
using Google.Protobuf.Collections;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Application.Core.Login
{
    public static class ServiceCollectionExtensions
    {
        private static IServiceCollection AddLoginHandlers(this IServiceCollection services)
        {
            services.AddSingleton<IPacketProcessor<ILoginClient>, LoginPacketProcessor>();

            var interfaceType = typeof(LoginHandlerBase);
            var implementations = interfaceType.Assembly.GetTypes()
                .Where(t => !t.IsAbstract && !t.IsInterface && interfaceType.IsAssignableFrom(t));

            foreach (var impl in implementations)
            {
                services.AddSingleton(impl);
            }
            services.AddSingleton<KeepAliveHandler<ILoginClient>>();
            services.AddSingleton<CustomPacketHandler<ILoginClient>>();
            return services;
        }

        public static IServiceCollection AddSessionManager(this IServiceCollection services)
        {
            services.AddSingleton<SessionCoordinator>();
            services.AddSingleton<HostHwidCache>();
            services.AddSingleton<SessionDAO>();
            services.AddSingleton<HwidAssociationExpiry>();
            services.AddSingleton<LoginStorage>();
            services.AddSingleton<LoginBypassCoordinator>();
            services.AddSingleton<SessionInitialization>();
            return services;
        }

        static IServiceCollection AddScheduleTask(this IServiceCollection services)
        {
            services.AddSingleton<RankingLoginTask>();
            services.AddSingleton<DueyFredrickTask>();
            services.AddSingleton<RankingCommandTask>();
            return services;
        }

        static IServiceCollection AddInvitationService(this IServiceCollection services)
        {
            services.AddSingleton<InviteMasterHandlerRegistry>();
            services.AddSingleton<InvitationService>();

            services.AddSingleton<InviteMasterHandler, PartyInviteHandler>();
            services.AddSingleton<InviteMasterHandler, GuildInviteHandler>();
            services.AddSingleton<InviteMasterHandler, AllianceInviteHandler>();
            services.AddSingleton<InviteMasterHandler, MessengerInviteHandler>();
            return services;
        }

        static IServiceCollection AddDataManager(this IServiceCollection services)
        {
            services.AddSingleton<CharacterManager>();
            services.AddSingleton<IDataStorage, CharacterManager>(sp => sp.GetRequiredService<CharacterManager>());

            services.AddSingleton<NoteManager>();
            services.AddSingleton<IDataStorage, NoteManager>(sp => sp.GetRequiredService<NoteManager>());

            services.AddSingleton<PLifeDataManager>();
            services.AddSingleton<IDataStorage, PLifeDataManager>(sp => sp.GetRequiredService<PLifeDataManager>());

            services.AddSingleton<NewYearCardManager>();
            services.AddSingleton<IDataStorage, NewYearCardManager>(sp => sp.GetRequiredService<NewYearCardManager>());

            services.AddSingleton<GiftManager>();
            services.AddSingleton<IDataStorage, GiftManager>(sp => sp.GetRequiredService<GiftManager>());

            services.AddSingleton<RingManager>();
            services.AddSingleton<IDataStorage, RingManager>(sp => sp.GetRequiredService<RingManager>());

            services.AddSingleton<PlayerShopManager>();
            services.AddSingleton<IDataStorage, PlayerShopManager>(sp => sp.GetRequiredService<PlayerShopManager>());

            services.AddSingleton<AccountHistoryManager>();
            services.AddSingleton<IDataStorage, AccountHistoryManager>(sp => sp.GetRequiredService<AccountHistoryManager>());
            services.AddSingleton<AccountBanManager>();
            services.AddSingleton<IDataStorage, AccountBanManager>(sp => sp.GetRequiredService<AccountBanManager>());

            services.AddSingleton<GachaponManager>();

            services.AddSingleton<RewardManager>();
            services.AddSingleton<IDataStorage, RewardManager>(sp => sp.GetRequiredService<RewardManager>());

            services.AddSingleton<DueyManager>();
            services.AddSingleton<IDataStorage, DueyManager>(sp => sp.GetRequiredService<DueyManager>());

            services.AddSingleton<MTSManager>();
            services.AddSingleton<IDataStorage, MTSManager>(sp => sp.GetRequiredService<MTSManager>());

            services.AddSingleton<AccountGameManager>();
            services.AddSingleton<IDataStorage, AccountGameManager>(sp => sp.GetRequiredService<AccountGameManager>());

            services.AddSingleton<AccountManager>();
            services.AddSingleton<IDataStorage, AccountManager>(sp => sp.GetRequiredService<AccountManager>());

            services.AddSingleton<ExpeditionManager>();
            services.AddSingleton<IDataStorage, ExpeditionManager>(sp => sp.GetRequiredService<ExpeditionManager>());

            services.TryAddSingleton<IPlayerNPCManager, DefaultPlayerNPCManager>();

            services.AddSingleton<BuddyManager>();

            services.AddSingleton<SystemManager>();

            services.AddSingleton<ServerManager>();
            services.AddSingleton<GuildManager>();
            services.AddSingleton<TeamManager>();
            services.AddSingleton<BuffManager>();
            services.AddSingleton<ChatRoomManager>();
            services.AddSingleton<CashShopDataManager>();
            services.AddSingleton<CashShopManager>();
            services.AddSingleton<InvitationManager>();

            services.AddSingleton<ShopManager>();
            services.AddSingleton<DropDataManager>();
            return services;
        }

        static IServiceCollection AddServices(this IServiceCollection services)
        {
            services.AddSingleton<LoginService>();
            services.AddSingleton<ItemService>();
            services.AddSingleton<ReportService>();
            services.AddSingleton<RankService>();
            services.AddSingleton<CreatePlayerService>();

            services.AddInvitationService();
            services.AddSingleton<CrossServerService>();

            services.AddInternalSessionHandlers();
            return services;
        }

        public static IServiceCollection AddLoginServer(this IServiceCollection services, IConfiguration configuration)
        {
            var dbType = configuration.GetValue<string>(AppSettingKeys.Database)!;
            var connectString = configuration.GetConnectionString(dbType)!;
            services.AddLoginServerDI(dbType, connectString);
            services.AddHostedService<MasterHost>();
            return services;
        }

        public static IServiceCollection AddLoginServerDI(this IServiceCollection services, string dbType, string connectString)
        {
            if (dbType == AppSettingKeys.ConnectStr_Sqlite)
            {
                EnsureSqliteDirectoryExists(connectString);
            }

            services.AddDbContextFactory<DBContext>(o =>
            {
                switch (dbType)
                {
                    case AppSettingKeys.ConnectStr_PostgreSql:
                        o.UseNpgsql(connectString, o => o.MigrationsAssembly("Application.Core.EF.PostgreSQL"));
                        break;
                    default:
                        o.UseSqlite(connectString, o => o.MigrationsAssembly("Application.Core.EF.Sqlite"));
                        break;
                }
            });

            var mapperConfig = TypeAdapterConfig.GlobalSettings;

            mapperConfig.Default
                    .UseDestinationValue(member => member.SetterModifier == AccessModifier.None &&
                                           member.Type.IsGenericType &&
                                           member.Type.GetGenericTypeDefinition() == typeof(RepeatedField<>));
            mapperConfig.Scan(typeof(ProtoMapper).Assembly);
            services.AddSingleton(mapperConfig);
            services.AddSingleton<IMapper, ServiceMapper>();

            services.AddLoginHandlers();

            services.AddSessionManager();

            services.AddDataManager();
            services.AddSingleton<AbstractMasterModule, MasterModule>();
            services.AddServices();
            services.AddMemoryCache();
            services.AddScheduleTask();

#if !IsStandalone
            services.AddGrpc(options =>
            {
                options.Interceptors.Add<LoggingInterceptor>();
            });
#endif

            services.AddSingleton<IServerBootstrap, DefaultMasterBootstrap>();
            services.AddSingleton<MasterServer>();
            return services;
        }

        /// <summary>
        /// SQLite 不会自动创建库文件所在目录，目录缺失时首次迁移会以
        /// "SQLite Error 14: 'unable to open database file'" 失败。
        /// 这里在注册 DbContext 前先补上目录，保证空目录/空数据卷也能直接启动。
        /// </summary>
        private static void EnsureSqliteDirectoryExists(string connectString)
        {
            var dataSource = new SqliteConnectionStringBuilder(connectString).DataSource;
            if (string.IsNullOrWhiteSpace(dataSource) || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
    }
}
