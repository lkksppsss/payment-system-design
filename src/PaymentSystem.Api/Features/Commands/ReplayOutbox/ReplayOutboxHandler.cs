using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Api.Features.Commands.ReplayOutbox;

/// <summary>
/// 重放死信：只有維運操作者能做（說明必填，<see cref="Actor"/> 已強制），次數歸零、時間窗重新起算、排成立刻重送，
/// 事件的 <c>EventId</c> 不變——所以商家若其實已經收到過，用 event ID 去重即可。
/// Outbox 狀態變更不在「錢有沒有動」的五個稽核實體之內，這裡以日誌留下操作者與說明。
/// </summary>
public class ReplayOutboxHandler(
    IOutboxRepository outbox,
    IMerchantRepository merchantRepository,
    IActorContext actorContext,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<ReplayOutboxHandler> logger) : IRequestHandler<ReplayOutboxCommand, ReplayOutboxResult>
{
    public async Task<ReplayOutboxResult> Handle(ReplayOutboxCommand request, CancellationToken cancellationToken)
    {
        Actor actor = actorContext.Current;
        if (actor.Type != ActorType.Operator)
        {
            return new ReplayOutboxResult(false, 0, "只有維運操作者能重放死信");
        }

        if ((request.EventId is null) == (request.MerchantPublicId is null))
        {
            return new ReplayOutboxResult(false, 0, "EventId 與 MerchantPublicId 必須擇一");
        }

        List<OutboxMessage> targets = [];

        if (request.EventId is Guid eventId)
        {
            OutboxMessage? message = await outbox.GetByEventIdAsync(eventId);
            if (message is null)
            {
                return new ReplayOutboxResult(false, 0, "Event not found");
            }

            targets.Add(message);
        }
        else
        {
            Merchant? merchant = merchantRepository.GetByPublicId(request.MerchantPublicId!.Value);
            if (merchant is null)
            {
                return new ReplayOutboxResult(false, 0, "Merchant not found");
            }

            targets.AddRange(await outbox.GetDeadForMerchantAsync(merchant.Id));
        }

        DateTimeOffset now = clock.UtcNow;
        int replayed = targets.Count(m => m.Replay(now));
        if (replayed == 0)
        {
            return new ReplayOutboxResult(false, 0, "沒有可重放的死信");
        }

        await unitOfWork.SaveChangesAsync();
        logger.LogWarning("維運 {Operator} 重放 {Count} 筆 Outbox 死信。說明：{Note}", actor.Id, replayed, actor.Note);

        return new ReplayOutboxResult(true, replayed, null);
    }
}
