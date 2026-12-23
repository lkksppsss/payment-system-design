using MediatR;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Api.Features.Queries.GetMerchantEvents;

/// <summary>
/// 商家主動拉取事件（design/08：重放是預設、**拉取是保險**）。用穩定游標分頁：「給我 <paramref name="AfterCursor"/> 之後的事件」，
/// 商家靠它補撈漏掉的，不漏也不重複。**不分送達狀態**都回——商家的目的就是補齊自己手上缺的。
/// 事件到達順序不保證，商家應以 Payment 當下狀態為準；event ID 用來去重。
/// **對外介面要求認證層確保商家只能拉自己的事件**（目前認證是佔位，見 ActorMiddleware）。
/// </summary>
public record GetMerchantEventsQuery(Guid MerchantPublicId, long AfterCursor, int Limit) : IRequest<MerchantEventsPage?>;

public record MerchantEventItem(long Cursor, Guid EventId, string EventType, string Payload, string DeliveryStatus, DateTimeOffset CreatedAt);

/// <param name="Events">這一頁的事件。</param>
/// <param name="NextCursor">下一次呼叫帶的游標；沒有更多時等於這次的 AfterCursor。</param>
/// <param name="HasMore">是否還有下一頁。</param>
public record MerchantEventsPage(IReadOnlyList<MerchantEventItem> Events, long NextCursor, bool HasMore);

public class GetMerchantEventsHandler(IMerchantRepository merchantRepository, IOutboxRepository outbox)
    : IRequestHandler<GetMerchantEventsQuery, MerchantEventsPage?>
{
    private const int MaxLimit = 200;

    public async Task<MerchantEventsPage?> Handle(GetMerchantEventsQuery request, CancellationToken cancellationToken)
    {
        Merchant? merchant = merchantRepository.GetByPublicId(request.MerchantPublicId);
        if (merchant is null)
        {
            return null;
        }

        int limit = Math.Clamp(request.Limit, 1, MaxLimit);

        // 多撈一筆來判斷還有沒有下一頁。
        IReadOnlyList<OutboxMessage> rows = await outbox.GetForMerchantAfterAsync(merchant.Id, request.AfterCursor, limit + 1);
        bool hasMore = rows.Count > limit;

        List<MerchantEventItem> page = rows.Take(limit)
            .Select(m => new MerchantEventItem(m.Id, m.EventId, m.EventType, m.Payload, m.Status.ToString(), m.CreatedAt))
            .ToList();

        long next = page.Count == 0 ? request.AfterCursor : page[^1].Cursor;
        return new MerchantEventsPage(page, next, hasMore);
    }
}
