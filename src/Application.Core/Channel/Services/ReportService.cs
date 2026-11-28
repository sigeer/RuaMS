using Application.Core.ServerTransports;

namespace Application.Core.Channel.Services
{
    public class ReportService
    {
        readonly IChannelServerTransport _transport;
        readonly WorldChannelServer _server;

        public ReportService(IChannelServerTransport transport, WorldChannelServer server)
        {
            _transport = transport;
            _server = server;
        }

        /// <summary>
        /// 提交举报。一元拿回结果后就地提示发起者（旧逻辑靠推送 handler 回推）。
        /// </summary>
        public async Task SendReport(Player chr, string victim, string text, int reason, string chatLog)
        {
            var res = await _transport.SendReport(new ProtoService.SendReportRequest
            {
                MasterId = chr.Id,
                Victim = victim,
                Text = text,
                Reason = reason,
                ChatLog = chatLog,
            });

            if (res.Code != 0)
            {
                await chr.Pink($"玩家 {victim} 不存在");
            }
        }
    }
}
