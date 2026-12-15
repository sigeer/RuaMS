/*
 * To change this template, choose Tools | Templates
 * and open the template in the editor.
 */

using Application.Shared.Login;

namespace client.autoban;



/**
 * @author kevintjuh93
 */
public class AutobanManager
{
    private ILogger log = LogFactory.GetLogger("AutobanManager");

    private Player chr;
    private Dictionary<AutobanFactory, int> points = new();
    private Dictionary<AutobanFactory, long> lastTime = new();
    private int misses = 0;
    private int lastmisses = 0;
    private int samemisscount = 0;
    private long[] _spam = new long[20];
    private int[] timestamp = new int[20];
    private byte[] timestampcounter = new byte[20];


    /// <summary>
    /// 从 Master 下发的角色快照恢复跨频道的累计记录。
    /// <para>
    /// 仅恢复 <see cref="points"/> / <see cref="lastTime"/> 与 miss 计数；
    /// spam / timestamp 是频道内短时防刷窗口，不跨频道迁移。
    /// </para>
    /// </summary>
    public AutobanManager(Player chr, ProtoModel.AutobanDataProto? data = null)
    {
        this.chr = chr;
        if (data == null)
        {
            return;
        }

        foreach (var entry in data.Points)
        {
            var fac = EnumClassCache<AutobanFactory>.GetValue(entry.Type);
            if (fac == null)
            {
                continue;
            }

            points[fac] = entry.Points;
            lastTime[fac] = entry.LastTime;
        }

        misses = data.Misses;
        lastmisses = data.LastMisses;
        samemisscount = data.SameMissCount;
    }

    public ProtoModel.AutobanDataProto ToProto()
    {
        var data = new ProtoModel.AutobanDataProto
        {
            Misses = misses,
            LastMisses = lastmisses,
            SameMissCount = samemisscount
        };
        foreach (var entry in points)
        {
            data.Points.Add(new ProtoModel.AutobanEntryProto
            {
                Type = entry.Key.name(),
                Points = entry.Value,
                LastTime = lastTime.GetValueOrDefault(entry.Key)
            });
        }
        return data;
    }

    /// <summary>
    /// 记录可疑行为告警：按忽略名单过滤后广播给 GM 并写日志，不封号。
    /// </summary>
    public void Alert(AutobanFactory type, string reason)
    {
        if (YamlConfig.config.server.USE_AUTOBAN)
        {
            if (chr == null || chr.Client.CurrentServer.NodeService.AutoBanManager.GetAutobanIngores().ContainsKey(chr.getId()))
            {
                return;
            }
            chr.Client.CurrentServer.NodeService.SendDropMessage(-1, chr.Name + " caused " + type.name() + " " + reason, true);
        }
        log.Information("Autoban alert - chr {CharacterName} caused {AutoBanType}-{AutoBanReason}", chr.Name, type.name(), reason);
    }

    /// <summary>
    /// 直接触发自动封号（不经过点数累计）。
    /// </summary>
    public async Task Autoban(AutobanFactory type, string reason)
    {
        if (YamlConfig.config.server.USE_AUTOBAN)
        {
            await Autoban("Autobanned for (" + type.name() + " : " + reason + ")");
        }
        log.Information("Autoban - chr {CharacterName} caused {AutoBanType}-{AutoBanReason}", chr.Name, type.name(), reason);
    }

    public async Task AddPoint(AutobanFactory fac, string reason)
    {
        if (YamlConfig.config.server.USE_AUTOBAN)
        {
            if (chr.isGM() || chr.isBanned())
            {
                return;
            }

            if (lastTime.TryGetValue(fac, out var value))
            {
                if (value < (chr.Client.CurrentServer.Node.getCurrentTime() - fac.getExpire()))
                {
                    points.AddOrUpdate(fac, points.GetValueOrDefault(fac) / 2); //So the points are not completely gone.
                }
            }
            if (fac.getExpire() != -1)
            {
                lastTime.AddOrUpdate(fac, chr.Client.CurrentServer.Node.getCurrentTime());
            }

            points.AddOrUpdate(fac, points.GetValueOrDefault(fac) + 1);

            if (points[fac] >= fac.getMaximum())
            {
                await Autoban(reason);
            }
        }
        // Lets log every single point too.
        log.Information("Autoban - chr {CharacterName} caused {AutoBanType} {BanReason}", chr.Name, fac.name(), reason);
    }

    async Task Autoban(string reason)
    {
        if (chr.isGM() || chr.isBanned())
        {  // thanks RedHat for noticing GM's being able to get banned
            return;
        }

        await chr.Client.CurrentServer.NodeService.AdminService.AutoBan(chr, BanReason.HACK, reason, -1);
    }

    public void addMiss()
    {
        this.misses++;
    }

    public async Task resetMisses()
    {
        if (lastmisses == misses && misses > 6)
        {
            samemisscount++;
        }
        if (samemisscount > 4)
        {
            await Autoban("You will be disconnected for miss godmode.");
        }
        //chr.autoban("Autobanned for : " + misses + " Miss godmode", 1);
        else if (samemisscount > 0)
        {
            this.lastmisses = misses;
        }
        this.misses = 0;
    }

    //Don't use the same type for more than 1 thing
    public void spam(int type)
    {
        this._spam[type] = chr.Client.CurrentServer.Node.getCurrentTime();
    }

    public void spam(int type, int timestamp)
    {
        this._spam[type] = timestamp;
    }

    public long getLastSpam(int type)
    {
        return _spam[type];
    }

    /**
     * Timestamp checker
     *
     * <code>type</code>:<br>
     * 1: Pet Food<br>
     * 2: InventoryMerge<br>
     * 3: InventorySort<br>
     * 4: SpecialMove<br>
     * 5: UseCatchItem<br>
     * 6: Item Drop<br>
     * 7: Chat<br>
     * 8: HealOverTimeHP<br>
     * 9: HealOverTimeMP<br>
     *
     * @param type type
     * @return Timestamp checker
     */
    public void setTimestamp(int type, int time, int times)
    {
        if (this.timestamp[type] == time)
        {
            this.timestampcounter[type]++;
            if (this.timestampcounter[type] >= times)
            {
                if (YamlConfig.config.server.USE_AUTOBAN)
                {
                    chr.getClient().Disconnect(false, false);
                }

                log.Information("Autoban - Chr {CharacterName} was caught spamming TYPE {AutoBanType} and has been disconnected", chr.getName(), type);
            }
        }
        else
        {
            this.timestamp[type] = time;
            this.timestampcounter[type] = 0;
        }
    }
}
