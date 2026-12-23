using System.Text;
using System.Text.Json;

using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Commands.ProcessPspWebhook;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// 通用 PSP webhook 接收端點（design/02-payment-state-machine.md §3，2026-09-17補——這個契約
/// 2026-08-25 定案後從沒真的落地過）。**Refund/Dispute 確認維持既有的手動端點**
/// （`RefundsController.Complete`／`DisputesController`）：兩者並存，手動端點是維運/測試用的
/// 覆蓋路徑（PSP 沒送到、或需要人工代為觸發時用），這裡才是真正對應「PSP 主動通知」的路徑。
/// 目前只接了 AML 凍結/解除兩種事件，見 <see cref="PspWebhookEvent"/>。
/// </summary>
[ApiController]
[Route("webhooks/psp")]
public class PspWebhookController(IMediator mediator) : ControllerBase
{
    public const string SignatureHeaderName = "X-Psp-Signature";

    [HttpPost]
    public async Task<IActionResult> Receive()
    {
        Request.EnableBuffering();
        string rawBody;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true))
        {
            rawBody = await reader.ReadToEndAsync();
        }
        Request.Body.Position = 0;

        string? signature = Request.Headers[SignatureHeaderName];

        PspWebhookEvent? parsedEvent;
        try
        {
            parsedEvent = JsonSerializer.Deserialize<PspWebhookEvent>(rawBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException)
        {
            parsedEvent = null;
        }

        ProcessPspWebhookResult result = await mediator.Send(new ProcessPspWebhookCommand(rawBody, signature, parsedEvent));

        return StatusCode(result.StatusCode, result.Message is null ? null : new { message = result.Message });
    }
}
