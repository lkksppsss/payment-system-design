using MediatR;

using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Api.Features.Commands.CrossBorder;

/// <summary>
/// 跨境出款各命令的共同骨架：載入 → 狀態轉移 ＋ 分錄 → 一次 SaveChanges。
/// 並發衝突（<see cref="CrossBorderTransfer.RowVersion"/>）不在這裡重試：重複的銀行回報／入帳通知
/// 撞上時，輸家直接回「請重試」，重試後會看到贏家的結果，不會雙重入帳（撤銷未提交的分錄）。
/// </summary>
public abstract class CrossBorderHandlerBase(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork)
{
    protected ICrossBorderTransferRepository Transfers => transfers;

    protected IUnitOfWork Work => unitOfWork;

    protected ILedgerRepository Ledger => ledger;

    protected CrossBorderTransfer? Load(Guid publicId) => transfers.GetByPublicId(publicId);

    protected static CrossBorderResult NotFound() => CrossBorderResult.Fail("CrossBorderTransfer not found");

    protected async Task<CrossBorderResult> CommitAsync(CrossBorderTransfer transfer, params LedgerTransaction[] transactions)
    {
        transfers.Save(transfer);
        foreach (LedgerTransaction transaction in transactions)
        {
            ledger.Add(transaction);
        }

        try
        {
            await Work.SaveChangesAsync();
            return CrossBorderResult.Ok(transfer);
        }
        catch (DbUpdateConcurrencyException)
        {
            foreach (LedgerTransaction transaction in transactions)
            {
                ledger.Discard(transaction);
            }

            await transfers.ReloadAsync(transfer);
            return CrossBorderResult.Fail("Concurrent update conflict, please retry", transfer);
        }
    }
}

public class CreateCrossBorderTransferHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork,
    IFxRateProvider rates, IClock clock, IdempotencyGuard idempotency)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<CreateCrossBorderTransferCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(CreateCrossBorderTransferCommand request, CancellationToken cancellationToken)
    {
        var scope = new IdempotencyScope(request.MerchantId, IdempotencyOperations.CrossBorderCreate, request.IdempotencyKey);
        var replay = idempotency.CheckOrStart<CrossBorderResult>(scope, request);
        if (replay is not null) return replay;
        CrossBorderTransfer transfer;
        try
        {
            decimal rate = rates.GetRate(request.SourceCurrency, request.TargetCurrency);
            var validity = TimeSpan.FromMinutes(request.QuoteValidityMinutes);
            transfer = request.Mode == TransferMode.FixedReceive
                ? CrossBorderTransfer.CreateFixedReceive(
                    new Money(request.AmountMinorUnit, request.TargetCurrency), request.SourceCurrency, rate,
                    validity, request.ToleranceMinorUnit, clock.UtcNow)
                : CrossBorderTransfer.CreateFixedPay(
                    new Money(request.AmountMinorUnit, request.SourceCurrency), request.TargetCurrency, rate,
                    validity, clock.UtcNow);

        }
        catch (ArgumentException ex)
        {
            var failure = CrossBorderResult.Fail(ex.Message);
            idempotency.Complete(scope, failure);
            await Work.SaveChangesAsync();
            return failure;
        }

        Transfers.Add(transfer);
        var result = CrossBorderResult.Ok(transfer);
        idempotency.Complete(scope, result);
        await Work.SaveChangesAsync();
        return result;
    }
}

/// <summary>
/// 入帳：先記帳（銀行事實無法拒收），再依狀態決定怎麼處理。
/// 原單已進退款流程的補款：**能以參考編號匹配到原單者**過篩查後自動退回付款人，
/// 篩查命中則只入帳、不自動退，回報人工覆核；匹配不到的入帳不在這裡處理（走人工覆核）。
/// </summary>
public class ReceiveCrossBorderFundsHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork,
    IFxRateProvider rates, ISanctionsScreeningClient screening, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<ReceiveCrossBorderFundsCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(ReceiveCrossBorderFundsCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Transfers.GetByBankReference(request.BankReference);
        if (transfer is null)
        {
            return CrossBorderResult.Fail("Unmatched incoming funds: route to manual review (reconciliation)");
        }

        var received = new Money(request.AmountMinorUnit, request.Currency);
        decimal currentRate = rates.GetRate(transfer.SourceCurrency, transfer.TargetCurrency);

        FundsReceiveOutcome outcome;
        try
        {
            outcome = transfer.ReceiveFunds(received, currentRate, clock.UtcNow);
        }
        catch (ArgumentException ex)
        {
            return CrossBorderResult.Fail(ex.Message, transfer);
        }

        switch (outcome)
        {
            case FundsReceiveOutcome.Accepted:
            case FundsReceiveOutcome.AwaitingTopUp:
                return await CommitAsync(transfer, CrossBorderLedger.FundsReceived(transfer, received, clock.UtcNow));

            case FundsReceiveOutcome.LateAfterRefund:
                // 入帳先記（負債貸方增加）；篩查乾淨才同一個交易內退回（借負債、貸銀行），否則留著等人工。
                LedgerTransaction receivedTx = CrossBorderLedger.FundsReceived(transfer, received, clock.UtcNow);
                if (await screening.HasHitAsync(transfer.PublicId, cancellationToken))
                {
                    CrossBorderResult held = await CommitAsync(transfer, receivedTx);
                    return held.Success
                        ? CrossBorderResult.Fail("Late funds recorded but sanctions screening hit: manual review, no auto refund", transfer)
                        : held;
                }

                return await CommitAsync(transfer, receivedTx, CrossBorderLedger.Refunded(transfer, received, clock.UtcNow));

            default:
                return CrossBorderResult.Fail($"Funds not expected in status {transfer.Status}: manual review", transfer);
        }
    }
}

/// <summary>
/// 轉出：先篩查（9d，轉出前再掃一次），命中進 <see cref="CrossBorderTransferStatus.ComplianceHold"/>，不退款。
/// 送銀行永遠帶 <see cref="CrossBorderTransfer.BankReference"/>；timeout 是「結果未知」不是失敗，不重送。
/// </summary>
public class DispatchCrossBorderTransferHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork,
    ISanctionsScreeningClient screening, IBankTransferClient bank, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<DispatchCrossBorderTransferCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(DispatchCrossBorderTransferCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        if (transfer.Status != CrossBorderTransferStatus.FundsReceived)
        {
            return CrossBorderResult.Fail($"Cannot dispatch in status {transfer.Status}", transfer);
        }

        if (await screening.HasHitAsync(transfer.PublicId, cancellationToken))
        {
            transfer.TryPlaceComplianceHold("Sanctions screening hit before dispatch");
            return await CommitAsync(transfer);
        }

        BankSubmitOutcome outcome;
        try
        {
            outcome = await bank.SubmitAsync(transfer.BankReference, transfer.Target, cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or HttpRequestException or TaskCanceledException)
        {
            outcome = BankSubmitOutcome.Unknown;
        }

        switch (outcome)
        {
            case BankSubmitOutcome.Accepted:
                transfer.TryMarkInTransit();
                return await CommitAsync(transfer, CrossBorderLedger.Dispatched(transfer, clock.UtcNow));

            case BankSubmitOutcome.Unknown:
                transfer.TryMarkOutcomeUnknown(bank.SupportsQuery);
                return await CommitAsync(transfer);

            default:
                return CrossBorderResult.Fail("Bank rejected the transfer", transfer);
        }
    }
}

public class ResolveUnknownTransferHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork,
    IBankTransferClient bank, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<ResolveUnknownTransferCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(ResolveUnknownTransferCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        if (transfer.Status != CrossBorderTransferStatus.OutcomeUnknown)
        {
            return CrossBorderResult.Fail($"Not in OutcomeUnknown (status={transfer.Status})", transfer);
        }

        BankQueryOutcome outcome = bank.SupportsQuery
            ? await bank.QueryAsync(transfer.BankReference, cancellationToken)
            : BankQueryOutcome.QueryUnsupported;

        switch (outcome)
        {
            case BankQueryOutcome.Accepted:
                transfer.TryMarkInTransit();
                return await CommitAsync(transfer, CrossBorderLedger.Dispatched(transfer, clock.UtcNow));

            case BankQueryOutcome.NotFound:
                // 確定沒送出：回 FundsReceived，之後可用同一個參考編號安全重送。
                transfer.TryResolveUnknownAsNotSent();
                return await CommitAsync(transfer);

            default:
                return CrossBorderResult.Fail("Bank cannot be queried: manual review required", transfer);
        }
    }
}

public class ConfirmCrossBorderDeliveryHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<ConfirmCrossBorderDeliveryCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(ConfirmCrossBorderDeliveryCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        if (!transfer.TryConfirmDelivered(clock.UtcNow))
        {
            // 重複的確認：已是 Delivered 視為達成（effectively-once），不重複記帳。
            return transfer.Status == CrossBorderTransferStatus.Delivered
                ? CrossBorderResult.Ok(transfer)
                : CrossBorderResult.Fail($"Cannot confirm delivery in status {transfer.Status}", transfer);
        }

        return await CommitAsync(transfer, CrossBorderLedger.Delivered(transfer, clock.UtcNow));
    }
}

public class ReturnCrossBorderTransferHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<ReturnCrossBorderTransferCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(ReturnCrossBorderTransferCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        if (request.ReturnFeeTargetMinorUnit < 0)
        {
            return CrossBorderResult.Fail("Return fee must not be negative", transfer);
        }

        bool returned;
        try
        {
            returned = transfer.TryReturnFromBank(request.Reason, request.ReturnFeeTargetMinorUnit);
        }
        catch (ArgumentException ex)
        {
            // 手續費超過客戶剩餘資金：不自動處理，退回給維運。
            return CrossBorderResult.Fail(ex.Message, transfer);
        }

        if (!returned)
        {
            return CrossBorderResult.Fail($"Cannot return in status {transfer.Status}", transfer);
        }

        // 退匯本身一筆；手續費另記一筆（0 元不記）。
        LedgerTransaction returnedTx = CrossBorderLedger.ReturnedFromBank(transfer, clock.UtcNow);
        LedgerTransaction? feeTx = CrossBorderLedger.ReturnFee(transfer, clock.UtcNow);
        return feeTx is null
            ? await CommitAsync(transfer, returnedTx)
            : await CommitAsync(transfer, returnedTx, feeTx);
    }
}

public class RequestCrossBorderRefundHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<RequestCrossBorderRefundCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(RequestCrossBorderRefundCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        // ComplianceHold 在這裡會被擋：合規命中不是一般失敗，不能走預設退款路徑。
        return transfer.TryRequestRefund()
            ? await CommitAsync(transfer)
            : CrossBorderResult.Fail($"Refund not allowed in status {transfer.Status}", transfer);
    }
}

public class CompleteCrossBorderRefundHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork, IClock clock)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<CompleteCrossBorderRefundCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(CompleteCrossBorderRefundCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        if (!transfer.TryCompleteRefund(clock.UtcNow))
        {
            return transfer.Status == CrossBorderTransferStatus.Refunded
                ? CrossBorderResult.Ok(transfer)
                : CrossBorderResult.Fail($"Cannot complete refund in status {transfer.Status}", transfer);
        }

        // 退回客戶剩餘資金（原付款扣掉已向客戶收回的退匯手續費）：尚未換匯，沒有匯損。
        return await CommitAsync(transfer, CrossBorderLedger.Refunded(transfer, transfer.NetCustomerFunds, clock.UtcNow));
    }
}

public class ResolveComplianceHoldHandler(
    ICrossBorderTransferRepository transfers, ILedgerRepository ledger, IUnitOfWork unitOfWork)
    : CrossBorderHandlerBase(transfers, ledger, unitOfWork), IRequestHandler<ResolveComplianceHoldCommand, CrossBorderResult>
{
    public async Task<CrossBorderResult> Handle(ResolveComplianceHoldCommand request, CancellationToken cancellationToken)
    {
        CrossBorderTransfer? transfer = Load(request.TransferPublicId);
        if (transfer is null)
        {
            return NotFound();
        }

        bool ok = request.Decision == ComplianceDecision.Release
            ? transfer.TryReleaseComplianceHold()
            : transfer.TryResolveHoldAsRefund();

        return ok
            ? await CommitAsync(transfer)
            : CrossBorderResult.Fail($"No compliance hold to resolve (status={transfer.Status})", transfer);
    }
}
