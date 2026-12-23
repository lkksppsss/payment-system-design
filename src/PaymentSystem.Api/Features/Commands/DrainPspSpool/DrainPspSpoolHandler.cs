using System.Text.Json;
using MediatR;
using PaymentSystem.Domain.Auditing;
using Microsoft.Extensions.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Features.Commands.AuthorizePayment;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.DrainPspSpool;

/// <summary>
/// 補寫 PSP 結果暫存區（design/08-launch-fear-list.md §3 第 1 發）：資料庫恢復後，把「PSP 已回應、但沒寫進資料庫」
/// 的授權結果重建成 <c>Payment</c>，**並補好冪等紀錄**——這一步是關鍵：商家之後用同一把 key 重送時才會重播
/// 同一個結果；若只補 Payment、冪等紀錄不在，重送會被當成全新請求、再打一次 PSP，造成重複授權。
///
/// 規則：
/// - **太新的不碰**（<see cref="MinAge"/>）：原請求可能還在跑、或商家的重送正在補寫，別搶。
/// - 資料庫已有付款時，仍核對歸屬、請求 hash 及完成紀錄，確認一致後才清暫存。
/// - 未決授權須有一致的 PSP 證據，不能靠時間判定已失敗。
/// - **不自動猜**：商家不存在、key 被用在不同內容的請求、冪等紀錄跟資料庫不一致——這些記 Critical、留在暫存區等人看。
/// </summary>
public class DrainPspSpoolHandler(
    IPspResultSpool spool,
    IPaymentRepository paymentRepository,
    IMerchantRepository merchantRepository,
    IdempotencyGuard idempotency,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<DrainPspSpoolHandler> logger, IServiceScopeFactory? scopes = null, IActorContext? actor = null) : IRequestHandler<DrainPspSpoolCommand, DrainPspSpoolResult>
{
    /// <summary>暫存多久以上才補寫。假設值：給原請求與商家的重送一點時間先自己完成。</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.FromMinutes(2);

    public async Task<DrainPspSpoolResult> Handle(DrainPspSpoolCommand request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        IReadOnlyList<PspResultSpoolEntry> entries = spool.List();
        return await Process(entries, now, cancellationToken);
    }

    private async Task<DrainPspSpoolResult> Process(IReadOnlyList<PspResultSpoolEntry> entries,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        long oldest = entries.Count == 0 ? 0 : Math.Max(0, (long)(now - entries.Min(e => e.SpooledAt)).TotalSeconds);

        int recovered = 0, alreadyRecorded = 0, skipped = 0, stuck = 0;

        foreach (PspResultSpoolEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (scopes is not null)
            {
                await using var child = scopes.CreateAsyncScope();
                var services = child.ServiceProvider;
                var current = services.GetRequiredService<IActorContext>();
                current.Set(actor?.IsSet == true ? actor.Current : Actor.Job("PspSpoolDrain"));
                if (actor is not null) current.CorrelationId = actor.CorrelationId;
                var worker = new DrainPspSpoolHandler(spool, services.GetRequiredService<IPaymentRepository>(),
                    services.GetRequiredService<IMerchantRepository>(), services.GetRequiredService<IdempotencyGuard>(),
                    services.GetRequiredService<IUnitOfWork>(), clock, logger) { MinAge = MinAge };
                try
                {
                    var one = await worker.Process([entry], now, cancellationToken);
                    recovered += one.Recovered;
                    alreadyRecorded += one.AlreadyRecorded;
                    skipped += one.Skipped;
                    stuck += one.Stuck;
                }
                catch (Exception ex) when (ex is DbUpdateException or IOException or UnauthorizedAccessException
                    or ArgumentException or InvalidOperationException or JsonException)
                {
                    logger.LogError("PSP entry isolated after {ErrorType}; evidence retained", ex.GetType().Name);
                    stuck++;
                }
                continue;
            }

            if (!IdempotencyScope.IsValidKey(entry.IdempotencyKey) || entry.AmountMinorUnit <= 0 ||
                entry.FeeAmountMinorUnit < 0 || entry.FeeAmountMinorUnit > entry.AmountMinorUnit ||
                string.IsNullOrWhiteSpace(entry.PspTransactionId) || entry.PspTransactionId.Length > 100)
            {
                stuck++;
                continue;
            }

            if (now - entry.SpooledAt < MinAge)
            {
                skipped++;
                continue;
            }

            if (entry.Operation != IdempotencyOperations.Authorize)
            {
                logger.LogCritical("Unscoped PSP spool entry requires manual reconciliation");
                stuck++;
                continue;
            }

            if (!AuthorizePaymentHandler.IsSupportedCurrency(entry.Currency))
            {
                logger.LogCritical("Unsupported currency in PSP spool; retain for manual reconciliation");
                stuck++;
                continue;
            }

            Merchant? merchant = merchantRepository.GetByPublicId(entry.MerchantPublicId);
            if (merchant is null)
            {
                logger.LogCritical("暫存的 PSP 授權結果（{PspTransactionId}）找不到商家 {Merchant}——可能是一筆已扣款但沒記錄的授權，需人工查證",
                    entry.PspTransactionId, entry.MerchantPublicId);
                stuck++;
                continue;
            }

            var scope = new IdempotencyScope(merchant.Id, IdempotencyOperations.Authorize, entry.IdempotencyKey);
            var existing = paymentRepository.GetByPspTransactionId(entry.PspTransactionId);
            var command = new AuthorizePaymentCommand(
                entry.MerchantPublicId, entry.AmountMinorUnit, entry.Currency, entry.FeeAmountMinorUnit, entry.IdempotencyKey);

            if (existing is not null && (existing.PspTransactionId != entry.PspTransactionId ||
                !AuthorizePaymentHandler.MatchesAuthorization(existing, merchant.Id, command, entry.Approved)))
            {
                logger.LogCritical("PSP spool and recorded payment disagree; manual reconciliation required");
                stuck++;
                continue;
            }

            try
            {
                AuthorizePaymentResult? replay = idempotency.CheckOrStart<AuthorizePaymentResult>(scope, command);
                if (replay is not null)
                {
                    if (existing is not null && replay.PaymentId == existing.PublicId && replay.Success == entry.Approved)
                    {
                        spool.Remove(entry.MerchantPublicId, IdempotencyOperations.Authorize, entry.IdempotencyKey);
                        alreadyRecorded++;
                        continue;
                    }
                    // 這把 key 已經有「完成」紀錄，Payment 卻不存在：兩邊不一致，不猜。
                    logger.LogCritical("暫存的 PSP 授權結果（{PspTransactionId}）對應的冪等紀錄已完成，但資料庫沒有這筆付款——資料不一致，需人工查證",
                        entry.PspTransactionId);
                    stuck++;
                    continue;
                }
            }
            catch (PendingAuthorizationException)
            {
                // 已核對相同範圍、內容和 PSP 暫存，允許補寫；RowVersion 防止同時完成。
            }
            catch (RequestInProgressException)
            {
                // 原請求的「處理中」紀錄還在：等卡住掃描判定它已死並清掉，下一輪再補。
                skipped++;
                continue;
            }
            catch (IdempotencyKeyReusedException)
            {
                logger.LogCritical("暫存的 PSP 授權結果（{PspTransactionId}）：同一把 key 已被用在內容不同的請求上，需人工查證",
                    entry.PspTransactionId);
                stuck++;
                continue;
            }

            var payment = existing ?? new Payment(
                merchant.Id,
                new Money(entry.AmountMinorUnit, entry.Currency),
                new Money(entry.FeeAmountMinorUnit, entry.Currency),
                entry.PspTransactionId);

            if (existing is null)
            {
                if (!payment.TryTransitionTo(entry.Approved ? PaymentStatus.Authorized : PaymentStatus.Failed))
                {
                    logger.LogCritical("Cannot record PSP authorization outcome; retain spool for reconciliation");
                    stuck++;
                    continue;
                }
                paymentRepository.Save(payment);
            }
            var result = AuthorizePaymentHandler.ResultFor(payment, entry.Approved, entry.DeclineReason);
            idempotency.Complete(scope, result);

            await unitOfWork.SaveChangesAsync();

            spool.Remove(entry.MerchantPublicId, IdempotencyOperations.Authorize, entry.IdempotencyKey);
            if (existing is null) recovered++; else alreadyRecorded++;
            logger.LogWarning("已把暫存的 PSP 授權結果（{PspTransactionId}）補寫回資料庫，付款 {PaymentId}", entry.PspTransactionId, payment.PublicId);
        }

        return new DrainPspSpoolResult(entries.Count, recovered, alreadyRecorded, skipped, stuck, oldest);
    }
}
