using Application.Core.EF;
using Application.EF;
using Application.Utility;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using ZLinq;

namespace Application.Core.Login.Shared
{
    /// <summary>
    /// 部分数据在内存里
    /// </summary>
    /// <typeparam name="TModel"></typeparam>
    public abstract class DataStorageBase<TKey, TModel, TEntity> : IDataStorage
        where TKey : notnull
        where TModel : class
        where TEntity : class, IKeyedEntity<TKey>
    {
        protected readonly IDbContextFactory<DBContext> _dbContextFactory;
        protected readonly IMapper _mapper;
        protected ConcurrentDictionary<TKey, StoreUnit<TModel>> _localData = new();
        protected TKey _localId = default!;
        protected ILogger<DataStorageBase<TKey, TModel, TEntity>> _logger;

        public StorageCategory Category { get; }

        protected DataStorageBase(StorageCategory category, IDbContextFactory<DBContext> dbContextFactory, IMapper mapper, ILogger<DataStorageBase<TKey, TModel, TEntity>> logger)
        {
            Category = category;
            _dbContextFactory = dbContextFactory;
            _mapper = mapper;
            _logger = logger;
        }

        public virtual async Task InitializeAsync(DBContext dbContext)
        {
            _logger.LogInformation("正在初始化 {DataCategory}", Category);

            _localId = (await dbContext.Set<TEntity>()
                .IgnoreQueryFilters()
                .OrderByDescending(x => x.Id)
                .Select(x => x.Id)
                .FirstOrDefaultAsync()) ?? default!;
        }

        protected abstract TKey GetKey(TModel model);

        void SetState(StoreFlag flag, TModel model)
        {
            var k = GetKey(model);
            if (_localData.TryGetValue(k, out var data))
            {
                // 用 Set 而不是分别写 Flag / Data：两者必须是一次原子更新（同一把锁、只进一次锁）。
                // 这是所有 SetDirty 的公共路径，每条快照同步都会走一遍。
                data.Set(model, flag);
            }
            else
            {
                _localData[k] = new StoreUnit<TModel>(flag, model);
            }
        }

        protected virtual void SetDirty(TModel model)
        {
            SetState(StoreFlag.AddOrUpdate, model);
        }

        protected virtual void SetCache(TModel model)
        {
            SetState(StoreFlag.Cached, model);
        }

        protected virtual void SetRemoved(TModel model)
        {
            SetState(StoreFlag.Remove, model);
        }

        public virtual List<TModel> Query(Expression<Func<TEntity, bool>> dbExpression, Func<TModel, bool> localExpression)
        {
            var localData = QueryLocal(localExpression);
            var localIds = localData.Select(x => GetKey(x)).ToList();

            List<TModel> dbList = [];
            using var dbContext = _dbContextFactory.CreateDbContext();
            var dbData = dbContext.Set<TEntity>().Where(dbExpression);
            // 用List不要用数组 
            if (localIds.Count > 0)
            {
                dbData = dbData.Where(x => !localIds.Contains(x.Id));
            }

            foreach (var dbItem in dbData)
            {
                var model = MapModel(dbItem);
                SetCache(model);
                dbList.Add(model);
            }

            localData.AddRange(dbList);

            return localData;
        }

        public virtual TModel? Find(Expression<Func<TEntity, bool>> dbExpression, Func<TModel, bool> localExpression)
        {
            var localDataR = _localData.Values.AsValueEnumerable().Where(x => localExpression(x.Data)).FirstOrDefault();
            if (localDataR != null)
            {
                if (localDataR.Flag != StoreFlag.Remove)
                    return localDataR.Data;
                else
                    return null;
            }

            using var dbContext = _dbContextFactory.CreateDbContext();

            var dbData = dbContext.Set<TEntity>().Where(dbExpression).FirstOrDefault();
            if (dbData != null)
            {
                var dbModel = MapModel(dbData);
                SetCache(dbModel);
                return dbModel;
            }
            return null;
        }

        public virtual TModel? Find(TKey key)
        {
            if (_localData.TryGetValue(key, out var data))
            {
                if (data.Flag != StoreFlag.Remove)
                    return data.Data;
                else
                    return null;
            }

            using var dbContext = _dbContextFactory.CreateDbContext();

            var dbData = dbContext.Set<TEntity>().Where(x => x.Id.Equals(key)).FirstOrDefault();
            if (dbData != null)
            {
                var localData = MapModel(dbData);
                SetCache(localData);
                return localData;
            }
            return null;
        }


        protected virtual TModel MapModel(TEntity entity)
        {
            return _mapper.Map<TModel>(entity);
        }


        protected List<TModel> QueryLocal(Func<TModel, bool>? func = null)
        {
            return _localData.Values.Where(x => (func == null || func(x.Data)) && x.Flag != StoreFlag.Remove).Select(x => x.Data).ToList();
        }

        /// <summary>
        /// 保存数据库
        /// <para>从_dirty中移除保存成功的项</para>
        /// </summary>
        /// <param name="dbContext"></param>
        /// <returns></returns>
        public virtual async Task Commit(DBContext dbContext)
        {
            _logger.LogInformation("正在保存 {DataCategory}...", Category);

            // 取出「脏」的那批，并记下每条当时的版本。
            // 提交在后台循环里跑，与命令循环并发：版本用于判断落库期间是否又被改过。
            var updateData = new Dictionary<TKey, (StoreUnit<TModel> Unit, int Version)>();
            foreach (var key in _localData.Keys.ToList())
            {
                if (!_localData.TryGetValue(key, out var unit))
                    continue;

                var snapshot = unit.Snapshot();
                if (snapshot.Flag != StoreFlag.Cached)
                    updateData[key] = (unit, snapshot.Version);
            }

            if (updateData.Count == 0)
            {
                _logger.LogInformation("正在保存 {DataCategory}...无修改，跳过", Category);
                return;
            }

            try
            {
                await CommitInternal(dbContext, updateData.ToDictionary(x => x.Key, x => x.Value.Unit));

                _logger.LogInformation("正在保存 {DataCategory}...{Count}条", Category, updateData.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "正在保存 {DataCategory}...{Status}", Category, "失败");
                throw;
            }
            finally
            {
                foreach (var kw in updateData)
                {
                    // 删除成功的条目要真正移出缓存；否则 Find 还会把它当作 Cached 返回。
                    // 期间又被改脏（版本变了）则保持现状：可能是「删除后又重建」，留给下次提交判断。
                    var (_, flag, version) = kw.Value.Unit.Snapshot();
                    if (flag == StoreFlag.Remove)
                    {
                        if (kw.Value.Unit.TryMarkCached(kw.Value.Version))
                            _localData.TryRemove(kw.Key, out _);
                        continue;
                    }

                    // 期间又被改脏的条目保持脏标记，留待下次提交；否则那次更新会被静默丢掉
                    kw.Value.Unit.TryMarkCached(kw.Value.Version);
                }
            }
        }

        protected virtual void CommitRemove(DBContext dbContext, TEntity? dbModel, TModel localModel)
        {
            if (dbModel != null)
            {
                dbContext.Set<TEntity>().Remove(dbModel);
            }
        }

        protected virtual void CommitAddOrUpdate(DBContext dbContext, TEntity? dbModel, TModel localModel)
        {
            if (dbModel == null)
            {
                dbModel = MapEntity(localModel);
                dbContext.Set<TEntity>().Add(dbModel);
            }
            else
            {
                MapExsitedEntity(localModel, dbModel);
            }
        }

        protected virtual TEntity MapEntity(TModel localModel)
        {
            return _mapper.Map<TEntity>(localModel);
        }

        protected virtual TEntity MapExsitedEntity(TModel localModel, TEntity dbModel)
        {
            return _mapper.Map(localModel, dbModel);
        }

        protected virtual async Task CommitInternal(DBContext dbContext, Dictionary<TKey, StoreUnit<TModel>> updateData)
        {
            var updatePackages = updateData.Keys.ToList();

            var allDbList = await dbContext.Set<TEntity>().Where(x => updatePackages.Contains(x.Id)).ToListAsync();
            foreach (var item in updateData)
            {
                // 取一致快照：Data 与 Flag 必须来自同一次读取，否则可能拿新 Flag 配旧 Data
                var (data, flag, _) = item.Value.Snapshot();

                var dbModel = allDbList.FirstOrDefault(x => x.Id.Equals(item.Key));
                if (flag == StoreFlag.Remove)
                {
                    CommitRemove(dbContext, dbModel, data);
                    continue;
                }

                CommitAddOrUpdate(dbContext, dbModel, data);
            }
            await dbContext.SaveChangesAsync();
        }
    }
}
