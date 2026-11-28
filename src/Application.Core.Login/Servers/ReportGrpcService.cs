using Microsoft.Extensions.DependencyInjection;
using Grpc.Core;

namespace Application.Core.Login.Servers
{
    /// <summary>
    /// 举报的一元调用。
    /// 原本是「频道发消息 → master 写库 → 双向流把响应推回频道」，而响应里只有举报者 id，
    /// 改成一元后举报者直接拿到结果码。
    /// </summary>
    internal class ReportGrpcService : ProtoService.ReportService.ReportServiceBase
    {
        readonly MasterServer _server;

        public ReportGrpcService(MasterServer server)
        {
            _server = server;
        }

        public override async Task<ProtoService.SendReportResponse> SendReport(
            ProtoService.SendReportRequest request, ServerCallContext context)
        {
            var reportService = _server.ServiceProvider.GetRequiredService<Application.Core.Login.Services.ReportService>();

            return await _server.Send(
                ctx => reportService.AddReport(request),
                nameof(SendReport));
        }
    }
}
