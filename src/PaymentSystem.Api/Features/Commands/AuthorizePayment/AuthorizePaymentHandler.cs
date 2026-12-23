using MediatR;

using Microsoft.Extensions.Logging;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Api.Features.Commands.AuthorizePayment;

/// <summary>
/// 首次授權先持久化未決紀錄。收到 PSP 結果先寫暫存，再將付款及完成標記一起提交。
/// 同鍵重送只讀取既有結果或查證，不能以逾時推定外部尚未執行。
/// </summary>
public class AuthorizePaymentHandler(
    IPaymentRepository paymentRepository,
    IMerchantRepository merchantRepository,
    IAuthorizationClient authorizationClient,
    IPspResultSpool spool,
    IdempotencyGuard idempotency,
    IUnitOfWork unitOfWork,
    ILogger<AuthorizePaymentHandler> logger) : IRequestHandler<AuthorizePaymentCommand, AuthorizePaymentResult>
{
    public async Task<AuthorizePaymentResult> Handle(AuthorizePaymentCommand request, CancellationToken cancellationToken)
    {
        Merchant? merchant = merchantRepository.GetByPublicId(request.MerchantPublicId);
        if (merchant is null)
        {
            return new AuthorizePaymentResult(false, null, "Merchant not found");
        }

        // 在冪等佔位前拒絕無效輸入，避免把未送出的授權留在 InProgress。
        if (!IsSupportedCurrency(request.Currency))
            return new AuthorizePaymentResult(false, null, "Unsupported currency");

        var scope = new IdempotencyScope(merchant.Id, IdempotencyOperations.Authorize, request.IdempotencyKey);
        var external = new AuthorizationRequest(request.AmountMinorUnit, request.Currency, scope.StorageKey);
        bool recovery = false;
        AuthorizePaymentResult? replay;
        try
        {
            replay = idempotency.CheckOrStart<AuthorizePaymentResult>(scope, request);
        }
        catch (PendingAuthorizationException)
        {
            // 僅同一商家、操作、內容且已有未決授權時，才可取證。絕不重送。
            recovery = true;
            replay = null;
        }
        if (replay is not null)
        {
            if (replay.PaymentId is Guid id)
            {
                var recorded = paymentRepository.GetByPublicId(id);
                if (recorded is null || !MatchesAuthorization(recorded, merchant.Id, request, replay.Success))
                    throw new PaymentResultUnknownException(request.IdempotencyKey,
                        new InvalidOperationException("Stored authorization and payment disagree"));
            }
            else if (replay.Success)
            {
                throw new PaymentResultUnknownException(request.IdempotencyKey,
                    new InvalidOperationException("Successful authorization has no payment"));
            }
            return replay;
        }

        if (request.AmountMinorUnit <= 0 || request.FeeAmountMinorUnit < 0 || request.FeeAmountMinorUnit > request.AmountMinorUnit)
            return await Finish(scope, new AuthorizePaymentResult(false, null, "Invalid amount or fee"));
        AuthorizationResult authResult;

        PspResultSpoolEntry? spooled;
        try
        {
            spooled = spool.Find(request.MerchantPublicId, IdempotencyOperations.Authorize, request.IdempotencyKey);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new PaymentResultUnknownException(request.IdempotencyKey, ex);
        }
        if (spooled is not null)
        {
            // 上次已經收到 PSP 的回應、但沒寫進資料庫（資料庫掛了或程序死了）：用同一份結果，**不再打 PSP**。
            if (!SameRequest(spooled, request))
            {
                throw new IdempotencyKeyReusedException(request.IdempotencyKey);
            }

            authResult = new AuthorizationResult(spooled.Approved, spooled.PspTransactionId, spooled.DeclineReason);
        }
        else
        {
            try
            {
                authResult = recovery
                    ? (await authorizationClient.QueryAsync(external, cancellationToken)
                        ?? throw new InvalidOperationException("PSP outcome cannot be verified"))
                    : await authorizationClient.AuthorizeAsync(external, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                throw new PaymentResultUnknownException(request.IdempotencyKey, ex);
            }

            // write-ahead：結果先落地，再寫資料庫。
            try
            {
                spool.Append(new PspResultSpoolEntry(
                    request.IdempotencyKey, request.MerchantPublicId, request.AmountMinorUnit, request.Currency,
                    request.FeeAmountMinorUnit, authResult.PspTransactionId, authResult.Approved, authResult.DeclineReason, DateTimeOffset.UtcNow, IdempotencyOperations.Authorize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogCritical("PSP result could not be durably spooled; reconcile with PSP");
                throw new PaymentResultUnknownException(request.IdempotencyKey, ex);
            }
        }

        // 從這裡起，PSP 的結果已經安全落地。資料庫相關的任何失敗都不能回泛用 500，而是「結果確認中」。
        try
        {
            AuthorizePaymentResult result = RecordResult(request, merchant, authResult);
            idempotency.Complete(scope, result);
            await unitOfWork.SaveChangesAsync();
            RemoveFromSpool(request.MerchantPublicId, request.IdempotencyKey);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("PSP 授權結果已落地，但寫入資料庫失敗（{ErrorType}），由背景補寫", ex.GetType().Name);
            throw new PaymentResultUnknownException(request.IdempotencyKey, ex);
        }
    }

    // 示範 PSP 的收單範圍。與退款、暫存和請求雜湊使用相同的原始大寫代碼。
    internal static bool IsSupportedCurrency(string? currency) => currency is "TWD" or "USD" or "JPY";

    private AuthorizePaymentResult RecordResult(AuthorizePaymentCommand request, Merchant merchant, AuthorizationResult authResult)
    {
        // 已經記過了（補寫程序先一步建好，或上一輪其實寫成功了只是回應沒送出去）：回同一筆，不重複建立。
        Payment? existing = paymentRepository.GetByPspTransactionId(authResult.PspTransactionId);
        if (existing is not null)
        {
            if (!MatchesAuthorization(existing, merchant.Id, request, authResult.Approved) ||
                existing.PspTransactionId != authResult.PspTransactionId)
                throw new InvalidOperationException("PSP result and payment disagree; manual reconciliation required");
            return ResultFor(existing, authResult.Approved, authResult.DeclineReason);
        }

        var payment = new Payment(merchant.Id, new Money(request.AmountMinorUnit, request.Currency),
            new Money(request.FeeAmountMinorUnit, request.Currency), authResult.PspTransactionId);
        if (!payment.TryTransitionTo(authResult.Approved ? PaymentStatus.Authorized : PaymentStatus.Failed))
            throw new InvalidOperationException("Cannot record PSP authorization outcome");
        paymentRepository.Save(payment);
        return ResultFor(payment, authResult.Approved, authResult.DeclineReason);
    }

    // 只核對原授權結果。已請款或已取消的付款不可倒退；Created 缺少授權證據，保留待查。
    internal static bool MatchesAuthorization(Payment payment, long merchantId, AuthorizePaymentCommand request, bool approved) =>
        payment.MerchantId == merchantId && payment.Currency == request.Currency &&
        payment.AmountMinorUnit == request.AmountMinorUnit && payment.FeeAmountMinorUnit == request.FeeAmountMinorUnit &&
        (approved
            ? payment.Status is PaymentStatus.Authorized or PaymentStatus.Captured or PaymentStatus.Voided
            : payment.Status == PaymentStatus.Failed && payment.AuthorizedAt is null);

    internal static AuthorizePaymentResult ResultFor(Payment payment, bool approved, string? reason) =>
        new(approved, payment.PublicId, approved ? null : (reason ?? "Declined"));

    private static bool SameRequest(PspResultSpoolEntry entry, AuthorizePaymentCommand request) =>
        entry.MerchantPublicId == request.MerchantPublicId
        && entry.AmountMinorUnit == request.AmountMinorUnit
        && entry.Currency == request.Currency
        && entry.FeeAmountMinorUnit == request.FeeAmountMinorUnit;

    /// <summary>資料庫已經存好了，暫存只是多餘的備份；刪不掉不影響結果（補寫程序之後會發現 Payment 已存在並自行清掉）。</summary>
    private void RemoveFromSpool(Guid merchantPublicId, string idempotencyKey)
    {
        try
        {
            spool.Remove(merchantPublicId, IdempotencyOperations.Authorize, idempotencyKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("已寫入資料庫，但清除暫存失敗（{ErrorType}），補寫程序會自行清理", ex.GetType().Name);
        }
    }

    private async Task<AuthorizePaymentResult> Finish(IdempotencyScope scope, AuthorizePaymentResult result)
    {
        idempotency.Complete(scope, result);
        await unitOfWork.SaveChangesAsync();
        return result;
    }
}
