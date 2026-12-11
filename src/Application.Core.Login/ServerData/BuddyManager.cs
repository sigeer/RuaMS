using Application.Core.Login.Models;
using Application.Core.Login.Services;
using Application.EF;
using Application.Shared.Constants;
using Application.Shared.Constants.Buddy;
using Application.Shared.Message;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Core.Login.ServerData
{
    public class BuddyManager
    {
        readonly MasterServer _server;



        public BuddyManager(MasterServer server)
        {
            _server = server;
        }

        public static ProtoModel.BuddyProto GetChrBuddyDto(int chrId, CharacterLiveObject buddyChr, string group = StringConstants.Buddy_DefaultGroup)
        {
            var hasBuddy = buddyChr.Character.Data.BuddyList.Any(x => x.Id == chrId);
            return new ProtoModel.BuddyProto
            {
                Channel = hasBuddy ? buddyChr.Channel : -1,
                ActualChannel = hasBuddy ? buddyChr.ActualChannel : -1,
                Group = group,
                Id = buddyChr.Character.Id,
                Name = buddyChr.Character.Name,
                MapId = buddyChr.Character.Map
            };
        }

        /// <summary>
        /// 建立双向好友关系，返回结果给调用方（不再广播推送）。
        /// <para>
        /// 旧实现通过 <c>BroadcastMessageN(OnBuddyAdd)</c> 把结果推到**所有频道**；
        /// 现在 AddBuddy / AddBuddyById 都是一元调用，结果直接由响应带回，频道侧就地处理。
        /// </para>
        /// </summary>
        Task<ProtoService.AddBuddyResponse> AddBuddy(CharacterLiveObject masterChr, CharacterLiveObject targetChr, string groupName = StringConstants.Buddy_DefaultGroup)
        {
            //masterChr.Character.Data.BuddyList.Add(new ProtoModel.BuddyProto { Id = targetChr.Character.Id, Group = groupName });
            //_server.CharacterManager.SetState(masterChr);

            var data = new ProtoService.AddBuddyResponse()
            {
                // 成功必须回 Code = 0：频道侧按 `Code == 0` 判断成功，原先这里写 1
                // 会让 AddBuddyById 的成功结果被当成失败处理（既有 bug，一并修正）。
                Code = 0,
                TargetId = targetChr.Character.Id,
                MasterId = masterChr.Character.Id,
                Buddy = GetChrBuddyDto(masterChr.Character.Id, targetChr)
            };
            return Task.FromResult(data);
        }

        /// <summary>
        /// 按名字加好友。结果直接返回给发起者。
        /// <para>
        /// 旧实现用 <c>BroadcastMessageN</c> 把 <c>AddBuddyResponse</c> 广播到**所有频道**，
        /// 而响应里带着 <c>MasterId</c>，只有发起者会用到——等于每个频道都收一份再各自丢弃。
        /// 改成一元后只回发起者这一条链路。
        /// </para>
        /// </summary>
        public Task<ProtoService.AddBuddyResponse> AddBuddyByName(ProtoService.AddBuddyRequest request)
        {
            var res = new ProtoService.AddBuddyResponse() { MasterId = request.MasterId, TargetName = request.TargetName };
            var masterChr = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (masterChr == null)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }

            var targetChr = _server.CharacterManager.FindPlayerByName(request.TargetName);
            if (targetChr == null)
            {
                res.Code = 1;
                return Task.FromResult(res);
            }

            res.TargetId = targetChr.Character.Id;
            res.Buddy = GetChrBuddyDto(res.MasterId, targetChr);
            return Task.FromResult(res);
        }

        /// <summary>
        /// 按 id 加好友（对方已发起邀请时，本方确认）。结果回给调用方。
        /// </summary>
        public Task<ProtoService.AddBuddyResponse> AddBuddyById(ProtoService.AddBuddyByIdRequest request)
        {
            var targetChr = _server.CharacterManager.FindPlayerById(request.TargetId);
            if (targetChr == null)
            {
                return Task.FromResult(new ProtoService.AddBuddyResponse { MasterId = request.MasterId, TargetId = request.TargetId, Code = 1 });
            }

            var masterChr = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (masterChr == null)
            {
                return Task.FromResult(new ProtoService.AddBuddyResponse { MasterId = request.MasterId, TargetId = request.TargetId, Code = 1 });
            }

            return AddBuddy(masterChr, targetChr);
        }
        public async Task SendBuddyChatAsync(string fromName, string text, int[] to)
        {
            var targetChr = _server.CharacterManager.FindPlayerByName(fromName);
            if (targetChr == null)
                return;

            var tos = to.Select(x => _server.CharacterManager.FindPlayerById(x))
                .Where(y => y != null && y.Channel > 0).ToList();
            await _server.Transport.SendMultiChatAsync(3, fromName, tos!, text);
        }

        public async Task BroadcastNoticeMessage(ProtoModel.SendBuddyNoticeMessageProto data)
        {
            var chr = _server.CharacterManager.FindPlayerById(data.MasterId)!;

            var buddies = chr.Character.Data.BuddyList.Select(x => x.Id).ToArray();
            await _server.DropWorldMessage(data.Type, data.Message, buddies);
        }

        /// <summary>
        /// 删除好友。结果码回给发起者。
        /// 旧实现推 <c>OnBuddyRemove</c> 给 <c>[MasterId, Buddyid]</c> 两个玩家，
        /// 但响应里的 <c>Code</c> 是「操作是否成功」，只有发起者需要。
        /// </summary>
        public Task<ProtoService.DeleteBuddyResponse> DeleteBuddy(ProtoService.DeleteBuddyRequest request)
        {
            var res = new ProtoService.DeleteBuddyResponse { MasterId = request.MasterId, Buddyid = request.Buddyid };
            var masterChr = _server.CharacterManager.FindPlayerById(request.MasterId);
            if (masterChr == null)
            {
                res.Code = 1;
            }
            //else
            //{
            //    var item = masterChr.Character.Data.BuddyList.FirstOrDefault(x => x.Id == request.Buddyid);
            //    masterChr.Character.Data.BuddyList.Remove(item);

            //    _server.CharacterManager.SetState(masterChr);
            //}

            return Task.FromResult(res);
        }

        public async Task SendWhisper(ProtoService.SendWhisperMessageRequest request)
        {
            var res = new ProtoService.SendWhisperMessageResponse() { Request = request };
            var senderChr = _server.CharacterManager.FindPlayerById(request.FromId);
            if (senderChr == null || senderChr.Channel <= 0)
            {
                res.Code = 1;
                await _server.Transport.SendMessageN(ChannelRecvCode.OnWhisper, res, [res.Request.FromId]);
                return;
            }

            var receiverChr = _server.CharacterManager.FindPlayerByName(request.TargetName);
            if (receiverChr == null || senderChr.Channel <= 0)
            {
                res.Code = 1;
                await _server.Transport.SendMessageN(ChannelRecvCode.OnWhisper, res, [res.Request.FromId]);
                return;
            }

            res.FromChannel = senderChr.Channel;
            res.FromName = senderChr.Character.Name;
            res.ReceiverId = receiverChr.Character.Id;

            await _server.Transport.SendMessageN(ChannelRecvCode.OnWhisper, res, [res.ReceiverId]);
        }

        /// <summary>
        /// 查询目标玩家所在位置（好友/私聊用）。
        /// <para>
        /// 纯查询，改成一元直接返回结果；旧实现把结果推 <c>OnBuddyLocation</c> 回频道。
        /// </para>
        /// <para>
        /// 顺带修正了一个既有 bug：旧代码在 if/else-if 之后**无条件**执行
        /// <c>res.Code = DiffChannel</c>，把前面 NotFound / NotOnlined / AwayWorld 全盖掉了，
        /// 所以「查不到人」也会回 DiffChannel。现在只在找到且在线时才是 DiffChannel。
        /// </para>
        /// </summary>
        public Task<ProtoService.GetLocationResponse> GetLocation(ProtoService.GetLocationRequest request)
        {
            var res = new ProtoService.GetLocationResponse() { MasterId = request.MasterId, TargetName = request.TargetName };
            var targetChr = _server.CharacterManager.FindPlayerByName(request.TargetName);
            if (targetChr == null)
                res.Code = (int)WhisperLocationResponseCode.NotFound;
            else if (targetChr.Channel == 0)
                res.Code = (int)WhisperLocationResponseCode.NotOnlined;
            else if (targetChr.Channel < 0)
                res.Code = (int)WhisperLocationResponseCode.AwayWorld;
            else
                res.Code = (int)WhisperLocationResponseCode.DiffChannel;

            return Task.FromResult(res);
        }
    }
}
