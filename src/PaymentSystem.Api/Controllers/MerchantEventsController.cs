using MediatR;
using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Features.Queries.GetMerchantEvents;

namespace PaymentSystem.Api.Controllers;

/// <summary>
/// 商家主動拉取事件（design/08-stuck-detection-and-outbox-giveup.md：重放是預設、拉取是保險）。
/// 商家用游標補撈漏掉的事件，靠 <c>eventId</c> 去重；到達順序不保證，應以 Payment 當下狀態為準。
/// </summary>
[ApiController]
[Route("merchants/{merchantId}/events")]
public class MerchantEventsController(IMediator mediator) : ControllerBase
{
    /// <param name="merchantId">商家的 PublicId。</param>
    /// <param name="after">游標：只回這個之後的事件；第一次傳 0，之後用上一頁回的 <c>nextCursor</c>。</param>
    /// <param name="limit">一頁幾筆（1–200）。</param>
    [HttpGet]
    public async Task<IActionResult> Get(Guid merchantId, [FromQuery] long after = 0, [FromQuery] int limit = 100)
    {
        MerchantEventsPage? page = await mediator.Send(new GetMerchantEventsQuery(merchantId, after, limit));
        return page is null ? NotFound() : Ok(page);
    }
}
