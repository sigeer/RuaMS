using Application.Core.Models;
using Application.Core.ServerTransports;
using Application.Resources.Messages;
using Application.Shared.Login;
using tools;

namespace Application.Core.Channel.Services
{
    public class AdminService
    {
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;
        readonly IMapper _mapper;

        public AdminService(IChannelServerTransport transport, WorldChannelServer server, IMapper mapper)
        {
            _transport = transport;
            _server = server;
            _mapper = mapper;
        }

        public Task AutoBan(Player chr, BanReason reason, string reasonDesc, int days, BanLevel level = BanLevel.All)
        {
            return Ban(ServerConstants.SystemCId, chr.Name, reason, reasonDesc, days, level);
        }

        /// <summary>
        /// 封号。一元拿回结果后给操作者反馈；被处理玩家的断线提示由 master 推送。
        /// </summary>
        public async Task Ban(int operatorAccId, string victim, BanReason reason, string? reasonDesc, int days, BanLevel level = BanLevel.OnlyAccount)
        {
            var res = await _transport.Ban(new ProtoService.BanRequest
            {
                OperatorId = operatorAccId,
                Victim = victim,
                Reason = (int)reason,
                ReasonDesc = reasonDesc,
                BanLevel = (int)level,
                Days = days
            });

            // 操作者反馈：失败提示，成功回 GM 特效
            await _server.SendToPlayerAsync(operatorAccId, chr =>
            {
                return chr.SendPacket(res.Code != 0
                    ? PacketCreator.getGMEffect(6, 1)
                    : PacketCreator.getGMEffect(4, 0));
            });
        }

        /// <summary>
        /// 解封。一元拿回结果后就地提示操作者。
        /// </summary>
        public async Task Unban(Player chr, string victim)
        {
            var res = await _transport.Unban(new ProtoService.UnbanRequest
            {
                OperatorId = chr.AccountId,
                Victim = victim,
            });

            if (res.Code == 0)
            {
                await chr.Pink("Unbanned " + victim);
            }
        }

        /// <summary>
        /// 设置 GM 等级。一元拿回结果后就地提示操作者。
        /// </summary>
        internal async Task SetGmLevel(Player chr, string victim, int newLevel)
        {
            var res = await _transport.SetGmLevel(new ProtoService.SetGmLevelRequest
            {
                OperatorId = chr.Id,
                Level = newLevel,
                TargetName = victim,
            });

            if (res.Code != 0)
            {
                await chr.Pink($"SetGmLevel failed: {victim} not found");
            }
        }


        public async Task SetFly(Player chr, bool v)
        {
            var data = await _transport.SendSetFly(new ProtoService.SetFlyRequest { CId = chr.Id, SetStatus = v });
            if (data.Code == 0)
            {
                string sendStr = "";
                if (data.Request.SetStatus)
                {
                    sendStr += "Enabled Fly feature (F1). With fly active, you cannot attack.";
                    if (!chr.Client.AccountEntity!.GmMode)
                    {
                        sendStr += " Re-login to take effect.";
                    }
                }
                else
                {
                    sendStr += "Disabled Fly feature. You can now attack.";
                    if (chr.Client.AccountEntity!.GmMode)
                    {
                        sendStr += " Re-login to take effect.";
                    }
                }

                chr.Notice(sendStr);
            }
        }

        public ProtoModel.OnlinedPlayerInfoProto[] GetOnlinedPlayers()
        {
            return _transport.GetOnlinedPlayers().List.ToArray();
        }

        /// <summary>
        /// 传送到玩家身边
        /// </summary>
        /// <param name="targetId"></param>
        [SupportRemoteCall(RemoteCallMethods.WarpPlayerByName)]
        public async Task WarpPlayerByName(Player chr, string victim)
        {
            var sameChannelSearch = chr.Client.CurrentServer.Players.getCharacterByName(victim);
            if (sameChannelSearch != null)
            {
                var map = sameChannelSearch.getMap();
                await chr.changeMap(map, sameChannelSearch.getPosition());
            }
            else
            {
                var res = await _transport.WarpPlayerByName(new ProtoService.WrapPlayerByNameRequest { MasterId = chr.Id, Victim = victim });

                if (res.Code != 0)
                {
                    await chr.Yellow(ClientMessage.PlayerNotOnlined, victim);
                }
                else
                {
                    // 目标在别的频道：把自己切过去
                    await chr.Client.ChangeChannel(res.TargetChannel);
                }
            }
        }

        public async Task SummonPlayerByName(Player chr, string victim)
        {
            var sameChannelSearch = chr.Client.CurrentServer.Players.getCharacterByName(victim);
            if (sameChannelSearch != null)
            {
                if (sameChannelSearch.getEventInstance() != null)
                {
                    // 处于事件中不能被传送走，避免影响其无法完成任务
                    await chr.Notice($"玩家 {victim} 正处于事件中，无法离开");
                    return;
                }

                var map = chr.getMap();
                await sameChannelSearch.changeMap(map, chr.getPosition());
            }
            else
            {
                var res = await _transport.SummonPlayerByName(new ProtoService.SummonPlayerByNameRequest { MasterId = chr.Id, Victim = victim });

                if (res.Code != 0)
                {
                    await chr.Yellow(ClientMessage.PlayerNotOnlined, victim);
                }
                // 成功时被召唤者的传送由 master 推送给目标所在频道，这里不需要额外处理
            }
        }

        public async Task DisconnectPlayerByName(Player chr, string victim)
        {
            var sameChannelSearch = chr.Client.CurrentServer.Players.getCharacterByName(victim);
            if (sameChannelSearch != null)
            {
                await sameChannelSearch.Client.Disconnect(false);
            }
            else
            {
                var res = await _transport.DisconnectPlayerByName(new ProtoService.DisconnectPlayerByNameRequest { MasterId = chr.Id, Victim = victim });

                if (res.Code != 0)
                {
                    await chr.Yellow(ClientMessage.PlayerNotOnlined, victim);
                }
                // 成功时被断开者的断线由 master 推送到其所在频道处理
            }
        }


        public async Task DisconnectAll(Player chr)
        {
            await _server.Transport.DisconnectAllNotifyAsync();
            // _transport.DisconnectAll(new ProtoService.DisconnectAllRequest { MasterId = chr.Id });
            await chr.Pink(ClientMessage.Command_Done, "dcall");
        }

        public List<ProtoModel.ClientInfo> GetOnliendClientInfo()
        {
            ProtoModel.GetAllClientInfo res = _transport.GetOnliendClientInfo();
            return res.List.ToList();
        }

        /// <summary>
        /// 停机
        /// </summary>
        /// <param name="delay">单位：秒。-1：立即</param>
        public void ShutdownMaster(Player chr, int delay = -1)
        {
            chr.Notice("服务器正在停止中...");
            _ = _transport.ShutdownMaster(new ProtoService.ShutdownMasterRequest() { DelaySeconds = delay });
        }

        internal void SavelAll()
        {
            _ = _server.Transport.SaveAllNotifyAsync();
        }


        internal string QueryExpeditionInfo(Player onlinedCharacter)
        {
            return "";
            //var dataSource = _transport.GetExpeditionInfo().List;
            //StringBuilder sb = new StringBuilder();
            //foreach (var ch in dataSource)
            //{
            //    sb.Append("==== 频道");
            //    sb.Append(ch.Channel);
            //    sb.Append(" ====");
            //    sb.Append("\r\n\r\n");
            //    var expeds = ch.Expeditions;
            //    if (expeds.Count == 0)
            //    {
            //        sb.Append("无");
            //        continue;
            //    }

            //    int id = 0;
            //    foreach (var exped in expeds)
            //    {
            //        id++;
            //        sb.Append("> Expedition " + id);

            //        sb.Append(">> Type: " + EnumClassCache<ExpeditionType>.Values[exped.Type].name());
            //        sb.Append(">> Status: " + (exped.Status == 1 ? "REGISTERING" : "UNDERWAY"));
            //        sb.Append(">> Size: " + exped.Members.Count);
            //        int memId = 1;
            //        foreach (var e in exped.Members)
            //        {
            //            if (e.Id == exped.LeaderId)
            //            {
            //                sb.Append(">>> Leader: " + e.Name);
            //            }
            //            else
            //            {
            //                sb.Append(">>> Member " + memId + ": " + e.Name);
            //                memId++;
            //            }

            //        }
            //        sb.Append("\r\n\r\n");
            //    }
            //}
            //return sb.ToString();
        }

        internal ServerState GetServerStats()
        {
            return _mapper.Map<ServerState>(_transport.GetServerState());
        }

        //public void printSessionTrace(IChannelClient c)
        //{
        //    string str = "Opened server sessions:\r\n\r\n";

        //    if (onlineClients.Count > 0)
        //    {
        //        var elist = onlineClients.OrderBy(x => x.Key).ToList();

        //        str += ("Current online clients:\r\n");
        //        foreach (var e in elist)
        //        {
        //            str += ("  " + e.Key + "\r\n");
        //        }
        //    }

        //    if (onlineRemoteHwids.Count > 0)
        //    {
        //        List<Hwid> hwids = onlineRemoteHwids.OrderBy(x => x.hwid).ToList();

        //        str += ("Current online HWIDs:\r\n");
        //        foreach (Hwid s in hwids)
        //        {
        //            str += ("  " + s + "\r\n");
        //        }
        //    }

        //    if (loginRemoteHosts.Count > 0)
        //    {
        //        var elist = loginRemoteHosts.OrderBy(x => x.Key).ToList();

        //        str += ("Current login sessions:\r\n");
        //        foreach (var e in elist)
        //        {
        //            str += ("  " + e.Key + ", IP: " + e.Value.RemoteAddress + "\r\n");
        //        }
        //    }

        //    TempConversation.Create(c, NpcId.TEMPLE_KEEPER)?.RegisterTalk(str);
        //}

        public List<string> GetChannelServerTasks()
        {
            return _server.TimerManager.TaskScheduler.Keys.OrderBy(x => x).ToList();
        }

        /// <summary>
        /// 关监狱。一元拿回结果后就地提示操作者；被关押者的时间更新由 master 推送。
        /// </summary>
        public async Task JailPlayer(int operatorId, string targetName, int minutes)
        {
            var res = await _transport.JailPlayer(new ProtoService.CreateJailRequest
            {
                MasterId = operatorId,
                TargetName = targetName,
                Minutes = minutes,
            });

            await _server.SendToPlayerAsync(operatorId, async chr =>
            {
                if (res.Code != 0)
                {
                    await chr.Pink(ClientMessage.PlayerNotFound);
                }
                else if (res.IsExtend)
                {
                    await chr.Pink(ClientMessage.Jail_ExtendResult, targetName, minutes.ToString());
                }
                else
                {
                    await chr.Pink(ClientMessage.Jail_Result, targetName, minutes.ToString());
                }
            });
        }

        /// <summary>
        /// 解除监狱。一元拿回结果后就地提示操作者；被释放者的通知由 master 推送。
        /// </summary>
        public async Task UnjailPlayer(Player chr, string targetName)
        {
            var res = await _transport.UnjailPlayer(new ProtoService.CreateUnjailRequest { MasterId = chr.Id, TargetName = targetName });

            if (res.Code == 0)
            {
                await chr.Yellow(ClientMessage.Command_Done, chr.getLastCommandMessage());
            }
            else if (res.Code == 1)
            {
                await chr.Pink(ClientMessage.PlayerNotFound);
            }
            else
            {
                await chr.Pink(ClientMessage.UnjailCommand_AlreadyFree);
            }
        }
    }
}
