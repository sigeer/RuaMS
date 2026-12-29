/*
 This file is part of the OdinMS Maple Story Server
 Copyright (C) 2008 Patrick Huy <patrick.huy@frz.cc>
 Matthias Butz <matze@odinms.de>
 Jan Christian Meyer <vimes@odinms.de>

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU Affero General Public License as
 published by the Free Software Foundation version 3 as published by
 the Free Software Foundation. You may not use, modify or distribute
 this program under any other version of the GNU Affero General Public
 License.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU Affero General Public License for more details.

 You should have received a copy of the GNU Affero General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */


using Application.Core.Channel.Commands;
using Application.Core.Game.Maps;
using Application.Core.Server.partyquest;
using Application.Utility.Pipeline;
using net.server.services.task.channel;
using System.Numerics;
using tools;

namespace Application.Core.Server.maps;


/// <summary>
/// 箱子之类的地图上可攻击的对象？
/// @author Lerk
/// @author Ronan
/// </summary>
public class Reactor : AbstractMapObject
{
    private int rid;
    private ReactorStats stats;
    private sbyte state;
    private sbyte evstate;
    private int delay;

    private string name;
    private bool alive;
    private bool shouldCollect;
    private bool attackHit;
    private ScheduledFuture? timeoutTask = null;
    private ICommand? delayedRespawnRun = null;
    private GuardianSpawnPoint? guardian = null;
    private sbyte facingDirection = 0;

    public Reactor(IMap map, Point pos, ReactorStats stats, int rid) : base(map, pos)
    {
        this.evstate = 0;
        this.stats = stats;
        this.rid = rid;
        this.alive = true;
        this.shouldCollect = true;
    }

    public void setShouldCollect(bool collect)
    {
        this.shouldCollect = collect;
    }

    public bool getShouldCollect()
    {
        return shouldCollect;
    }

    public void setState(sbyte state)
    {
        this.state = state;
    }

    public sbyte getState()
    {
        return state;
    }

    public void setEventState(sbyte substate)
    {
        this.evstate = substate;
    }

    public sbyte getEventState()
    {
        return evstate;
    }

    public ReactorStats getStats()
    {
        return stats;
    }

    public int getId()
    {
        return rid;
    }

    public void setDelay(int delay)
    {
        this.delay = delay;
    }

    public int getDelay()
    {
        return delay;
    }

    public override MapObjectType getType()
    {
        return MapObjectType.REACTOR;
    }

    public int getReactorType()
    {
        return stats.getType(state);
    }

    public bool isRecentHitFromAttack()
    {
        return attackHit;
    }

    public ItemQuantity? getReactItem(sbyte index)
    {
        return stats.getReactItem(state, index);
    }

    public bool isAlive()
    {
        return alive;
    }

    public bool isActive()
    {
        return alive && stats.getType(state) != -1;
    }

    public void setAlive(bool alive)
    {
        this.alive = alive;
    }

    public override async Task sendDestroyData(IChannelClient client)
    {
        await client.SendPacket(makeDestroyData());
    }

    public Packet makeDestroyData()
    {
        return PacketCreator.destroyReactor(this);
    }

    public override async Task sendSpawnData(IChannelClient client)
    {
        if (this.isAlive())
        {
            await client.SendPacket(makeSpawnData());
        }
    }

    public Packet makeSpawnData()
    {
        return PacketCreator.spawnReactor(this);
    }

    public async Task resetReactorActions(int newState)
    {
        setState((sbyte)newState);
        await cancelReactorTimeout();
        setShouldCollect(true);
        await refreshReactorTimeout();
    }

    public async Task forceHitReactor(sbyte newState)
    {
        await this.resetReactorActions(newState);
        await BroadcastMap(PacketCreator.triggerReactor(this, 0));
    }

    public async Task tryForceHitReactor(sbyte newState)
    {  // weak hit state signal, if already changed reactor state before timeout then drop this

        await this.resetReactorActions(newState);
        await BroadcastMap(PacketCreator.triggerReactor(this, 0));
    }

    public async Task cancelReactorTimeout()
    {
        if (timeoutTask != null)
        {
            await timeoutTask.CancelAsync(false);
            timeoutTask = null;
        }
    }

    private async Task refreshReactorTimeout()
    {
        int timeOut = stats.getTimeout(state);
        if (timeOut > -1)
        {
            sbyte nextState = stats.getTimeoutState(state);

            timeoutTask = await MapModel.ChannelServer.TimerManager.schedule(() =>
            {
                timeoutTask = null;

                MapModel.Send(async map =>
                {
                    await tryForceHitReactor(nextState);
                });
            }, timeOut);
        }
    }

    public async Task delayedHitReactor(IChannelClient c, long delay)
    {
        await c.CurrentServer.TimerManager.schedule(() =>
          {
              MapModel.Send(async map =>
              {
                  await hitReactor(c);
              });
          }, delay);
    }

    public async Task hitReactor(IChannelClient c)
    {
        await hitReactor(false, 0, 0, 0, c);
    }

    public async Task hitReactor(bool wHit, int charPos, short stance, int skillid, IChannelClient c)
    {
        try
        {
            if (!this.isActive())
            {
                return;
            }


            await cancelReactorTimeout();
            attackHit = wHit;

            await c.OnlinedCharacter.Debug(NoticeType.Pink, "Hitted REACTOR " + this.getId() + " with POS " + charPos + " , STANCE " + stance + " , SkillID " + skillid + " , STATE " + state + " STATESIZE " + stats.getStateSize(state));
            await c.CurrentServer.NodeService.PluginManager.ReactorHit(c, this);

            int reactorType = stats.getType(state);
            if (reactorType < 999 && reactorType != -1)
            {
                //type 2 = only hit from right (kerning swamp plants), 00 is air left 02 is ground left
                if (!(reactorType == 2 && (stance == 0 || stance == 2)))
                {
                    //get next state
                    for (byte b = 0; b < stats.getStateSize(state); b++)
                    {
                        //YAY?
                        var activeSkills = stats.getActiveSkills(state, b);
                        if (activeSkills != null)
                        {
                            if (!activeSkills.Contains(skillid))
                            {
                                continue;
                            }
                        }

                        this.state = stats.getNextState(state, b);
                        sbyte nextState = stats.getNextState(state, b);
                        bool isInEndState = nextState < this.state;
                        if (isInEndState)
                        {
                            //end of reactor
                            if (reactorType < 100)
                            {
                                //reactor broken
                                if (delay > 0)
                                {
                                    await MapModel.destroyReactor(getObjectId());
                                }
                                else
                                {
                                    //trigger as normal
                                    await BroadcastMap(PacketCreator.triggerReactor(this, stance));
                                }
                            }
                            else
                            {
                                //item-triggered on step
                                await BroadcastMap(PacketCreator.triggerReactor(this, stance));
                            }

                            await Act(c);
                        }
                        else
                        {
                            //reactor not broken yet
                            await BroadcastMap(PacketCreator.triggerReactor(this, stance));
                            if (state == stats.getNextState(state, b))
                            {
                                //current state = next state, looping reactor
                                await Act(c);
                            }

                            setShouldCollect(true);     // refresh collectability on item drop-based reactors
                            await refreshReactorTimeout();
                        }
                        break;
                    }
                }
            }
            else
            {
                state++;
                await BroadcastMap(PacketCreator.triggerReactor(this, stance));
                if (this.getId() != 9980000 && this.getId() != 9980001)
                {
                    await Act(c);
                }

                setShouldCollect(true);
                await refreshReactorTimeout();
            }


        }
        catch (Exception e)
        {
            Log.Logger.Error(e.ToString());
        }
    }

    /// <summary>
    /// 只要箱子能重生，就不会从地图上移除，只是看不见
    /// 2次调用才会真的移除？
    /// </summary>
    /// <returns></returns>
    public async Task<bool> destroy()
    {
        bool alive = this.isAlive();
        // reactor neither alive nor in delayed respawn, remove map object allowed
        if (alive)
        {
            this.setAlive(false);
            await this.cancelReactorTimeout();

            if (this.getDelay() > 0)
            {
                this.delayedRespawn();
            }
        }
        else
        {
            return delayedRespawnRun == null;
        }


        await BroadcastMap(PacketCreator.destroyReactor(this));
        return false;
    }

    public async Task respawn(bool fromDestroyed = true)
    {
        await this.resetReactorActions(0);
        this.setAlive(true);

        if (fromDestroyed)
        {
            await BroadcastMap(this.makeSpawnData());
        }
        else
        {
            await BroadcastMap(PacketCreator.triggerReactor(this, 0));
        }

    }

    public void delayedRespawn()
    {
        delayedRespawnRun = new ReactorRespawnCommand(this, true);

        OverallService service = MapModel.getChannelServer().OverallService;
        service.registerOverallAction(MapModel.getId(), delayedRespawnRun, this.getDelay());
    }

    public bool forceDelayedRespawn()
    {
        if (delayedRespawnRun != null)
        {
            OverallService service = MapModel.getChannelServer().OverallService;
            service.forceRunOverallAction(MapModel.getId(), delayedRespawnRun);
            return true;
        }
        else
        {
            return false;
        }
    }

    public Rectangle getArea()
    {
        return new Rectangle(getPosition().X + stats.getTL().X, getPosition().Y + stats.getTL().Y, stats.getBR().X - stats.getTL().X, stats.getBR().Y - stats.getTL().Y);
    }

    public string getName()
    {
        return name;
    }

    public void setName(string name)
    {
        this.name = name;
    }

    public GuardianSpawnPoint? getGuardian()
    {
        return guardian;
    }

    public void setGuardian(GuardianSpawnPoint? guardian)
    {
        this.guardian = guardian;
    }

    public void setFacingDirection(sbyte facingDirection)
    {
        this.facingDirection = facingDirection;
    }

    public sbyte getFacingDirection()
    {
        return facingDirection;
    }

    public override int GetSourceId()
    {
        return getId();
    }

    public override string GetName()
    {
        return getName();
    }

    public bool CheckHitItem(MapItem mapItem)
    {
        if (getReactorType() != 100)
        {
            return false;
        }

        if (!getArea().Contains(mapItem.getPosition()))
        {
            return false;
        }

        var reactItem = getReactItem(getEventState());
        if (reactItem == null)
        {
            return false;
        }

        return reactItem.ItemId == mapItem.getItemId() && reactItem.Quantity == mapItem.getItem()!.getQuantity();
    }

    public async Task HitByMapItem(MapItem mapItem)
    {
        if (getReactorType() == 100)
        {
            if (getShouldCollect() == true && mapItem != null && mapItem == MapModel.getMapObject(mapItem.getObjectId()))
            {
                if (mapItem.isPickedUp())
                {
                    return;
                }

                var ownerClient = mapItem.getOwnerClient();
                if (ownerClient == null)
                {
                    return;
                }

                await MapModel.pickItemDrop(PacketCreator.removeItemFromMap(mapItem.getObjectId(), DropLeaveFieldType.Expired, 0), mapItem);
                setShouldCollect(false);

                await hitReactor(ownerClient);

                if (getDelay() > 0)
                {
                    var reactorMap = getMap();

                    OverallService service = reactorMap.getChannelServer().OverallService;
                    service.registerOverallAction(reactorMap.getId(), new ReactorRespawnCommand(this, false), getDelay());
                }

            }
        }
    }

    public Task Act(IChannelClient c)
    {
        return c.CurrentServer.NodeService.PluginManager.ReactorAct(c, this);
    }

    public Task Touch(IChannelClient c)
    {
        return c.CurrentServer.NodeService.PluginManager.ReactorTouch(c, this);
    }

    public Task Untouch(IChannelClient c)
    {
        return c.CurrentServer.NodeService.PluginManager.ReactorUntouch(c, this);
    }
    public override VisionType GetVisionTypeForPlayer(Player chr)
    {
        if (!isAlive())
        {
            return VisionType.Invisible;
        }

        return base.GetVisionTypeForPlayer(chr);
    }

    public override void Mount(IMap map)
    {
        base.Mount(map);

        _ = resetReactorActions(0);
    }
}
