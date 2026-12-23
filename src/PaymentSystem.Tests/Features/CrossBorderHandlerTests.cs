using PaymentSystem.Api.Features.Commands.CrossBorder;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class CrossBorderHandlerTests
{
    private readonly InMemoryCrossBorderTransferRepository _transfers = new();
    private readonly InMemoryLedgerRepository _ledger = new();
    private readonly NoOpUnitOfWork _uow = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 10, 28, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeFxRateProvider _rates = new();
    private readonly FakeBankTransferClient _bank = new();
    private readonly FakeSanctionsScreeningClient _screening = new();

    private async Task<CrossBorderTransfer> CreateFundedAsync()
    {
        var create = await new CreateCrossBorderTransferHandler(_transfers, _ledger, _uow, _rates, _clock, new IdempotencyGuard(new InMemoryIdempotencyStore(), _clock))
            .Handle(new CreateCrossBorderTransferCommand(TransferMode.FixedReceive, 1_000_000, "TWD", "USD", 30, 0, 1, Guid.NewGuid().ToString()), default);
        var transfer = _transfers.GetByPublicId(create.TransferPublicId!.Value)!;
        await Receive(transfer, 31_500_000);
        return transfer;
    }

    private Task<CrossBorderResult> Receive(CrossBorderTransfer t, long amount) =>
        new ReceiveCrossBorderFundsHandler(_transfers, _ledger, _uow, _rates, _screening, _clock)
            .Handle(new ReceiveCrossBorderFundsCommand(t.BankReference, amount, "TWD"), default);

    private Task<CrossBorderResult> Dispatch(CrossBorderTransfer t) =>
        new DispatchCrossBorderTransferHandler(_transfers, _ledger, _uow, _screening, _bank, _clock)
            .Handle(new DispatchCrossBorderTransferCommand(t.PublicId), default);

    private Task<CrossBorderResult> ResolveUnknown(CrossBorderTransfer t) =>
        new ResolveUnknownTransferHandler(_transfers, _ledger, _uow, _bank, _clock)
            .Handle(new ResolveUnknownTransferCommand(t.PublicId), default);

    private static long Net(IEnumerable<LedgerTransaction> txs, string account, string ccy) =>
        txs.SelectMany(x => x.Entries).Where(e => e.AccountId == account && e.Currency == ccy)
            .Sum(e => e.Direction == LedgerDirection.Debit ? e.AmountMinorUnit : -e.AmountMinorUnit);

    [Fact]
    public async Task 完整流程_入帳到送達_在途款項歸零()
    {
        var t = await CreateFundedAsync();
        Assert.True((await Dispatch(t)).Success);
        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);

        var done = await new ConfirmCrossBorderDeliveryHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ConfirmCrossBorderDeliveryCommand(t.PublicId), default);

        Assert.True(done.Success);
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.FundsInTransit, "USD"));
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD")); // 負債貸 31,500,000 後被沖平
    }

    [Fact]
    public async Task 重複的送達確認不重複記帳()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);
        var handler = new ConfirmCrossBorderDeliveryHandler(_transfers, _ledger, _uow, _clock);
        await handler.Handle(new ConfirmCrossBorderDeliveryCommand(t.PublicId), default);
        int count = _ledger.All.Count;

        var again = await handler.Handle(new ConfirmCrossBorderDeliveryCommand(t.PublicId), default);

        Assert.True(again.Success);
        Assert.Equal(count, _ledger.All.Count);
    }

    // ── 故障案例：銀行 timeout 後重送 ──

    [Fact]
    public async Task timeout後進OutcomeUnknown_不自動重送()
    {
        var t = await CreateFundedAsync();
        _bank.NextSubmit = BankSubmitOutcome.Unknown;
        _bank.BankAcceptsOnUnknown = true;

        await Dispatch(t);

        Assert.Equal(CrossBorderTransferStatus.OutcomeUnknown, t.Status);
        Assert.Single(_bank.SubmittedReferences);
        Assert.DoesNotContain(_ledger.All, x => x.Entries.Any(e => e.AccountId == CrossBorderLedger.FundsInTransit)); // 結果未知不記在途
        // 再次 Dispatch 被狀態擋下，不會第二次送銀行
        Assert.False((await Dispatch(t)).Success);
        Assert.Single(_bank.SubmittedReferences);
    }

    [Fact]
    public async Task 結果未知_查到銀行已受理_進InTransit且只記一次在途()
    {
        var t = await CreateFundedAsync();
        _bank.NextSubmit = BankSubmitOutcome.Unknown;
        _bank.BankAcceptsOnUnknown = true;
        await Dispatch(t);

        var result = await ResolveUnknown(t);

        Assert.True(result.Success);
        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);
        Assert.Equal(1_000_000, Net(_ledger.All, CrossBorderLedger.FundsInTransit, "USD"));
        Assert.Equal(1, _bank.BankSideAcceptedCount);
    }

    [Fact]
    public async Task 結果未知_查到銀行沒收到_回FundsReceived_重送沿用同一參考編號且銀行端只一筆()
    {
        var t = await CreateFundedAsync();
        _bank.NextSubmit = BankSubmitOutcome.Unknown;
        _bank.BankAcceptsOnUnknown = false;
        await Dispatch(t);
        await ResolveUnknown(t);
        Assert.Equal(CrossBorderTransferStatus.FundsReceived, t.Status);

        _bank.NextSubmit = BankSubmitOutcome.Accepted;
        await Dispatch(t);

        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);
        Assert.Equal(2, _bank.SubmittedReferences.Count);
        Assert.Single(_bank.SubmittedReferences.Distinct()); // 兩次送出同一個參考編號
        Assert.Equal(1, _bank.BankSideAcceptedCount);
    }

    [Fact]
    public async Task 銀行沒有查詢介面_結果未知只能人工覆核()
    {
        var t = await CreateFundedAsync();
        _bank.SupportsQuery = false;
        _bank.NextSubmit = BankSubmitOutcome.Unknown;
        await Dispatch(t);

        var result = await ResolveUnknown(t);

        Assert.False(result.Success);
        Assert.True(t.NeedsManualReview);
        Assert.Equal(CrossBorderTransferStatus.OutcomeUnknown, t.Status);
    }

    // ── 故障案例：退款核准後補款才到 ──

    [Fact]
    public async Task 退款後補款才到_匹配原單自動退回_兩筆分錄且客戶負債歸零()
    {
        var create = await new CreateCrossBorderTransferHandler(_transfers, _ledger, _uow, _rates, _clock, new IdempotencyGuard(new InMemoryIdempotencyStore(), _clock))
            .Handle(new CreateCrossBorderTransferCommand(TransferMode.FixedReceive, 1_000_000, "TWD", "USD", 30, 0, 1, Guid.NewGuid().ToString()), default);
        var t = _transfers.GetByPublicId(create.TransferPublicId!.Value)!;
        _rates.Rate = 31.8m;
        _clock.Advance(TimeSpan.FromMinutes(31));
        await Receive(t, 31_500_000); // 過期、匯率變差 → AwaitingTopUp
        Assert.Equal(CrossBorderTransferStatus.AwaitingTopUp, t.Status);

        await new RequestCrossBorderRefundHandler(_transfers, _ledger, _uow)
            .Handle(new RequestCrossBorderRefundCommand(t.PublicId), default);
        await new CompleteCrossBorderRefundHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new CompleteCrossBorderRefundCommand(t.PublicId), default);
        _clock.Advance(TimeSpan.FromMinutes(40));

        var late = await Receive(t, 300_000);

        Assert.True(late.Success);
        Assert.Equal(CrossBorderTransferStatus.Refunded, t.Status);
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD")); // 全額都退清
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.Bank, "TWD"));
    }

    [Fact]
    public async Task 退款後補款_篩查命中_只入帳不自動退_回報人工覆核()
    {
        var t = await CreateFundedAsync();
        await new RequestCrossBorderRefundHandler(_transfers, _ledger, _uow)
            .Handle(new RequestCrossBorderRefundCommand(t.PublicId), default);
        _screening.Hit = true;

        var late = await Receive(t, 300_000);

        Assert.False(late.Success);
        Assert.Contains("manual review", late.ErrorMessage);
        Assert.Equal(300_000, -Net(_ledger.All.TakeLast(1), CrossBorderLedger.CustomerFundsLiability, "TWD")); // 只有入帳那筆，沒有退回
    }

    [Fact]
    public async Task 匹配不到原單的入帳_不處理_走人工覆核()
    {
        var result = await new ReceiveCrossBorderFundsHandler(_transfers, _ledger, _uow, _rates, _screening, _clock)
            .Handle(new ReceiveCrossBorderFundsCommand("XB-unknown", 1000, "TWD"), default);

        Assert.False(result.Success);
        Assert.Contains("manual review", result.ErrorMessage);
        Assert.Empty(_ledger.All);
    }

    // ── 9d 合規凍結 ──

    [Fact]
    public async Task 轉出前篩查命中_進凍結_不送銀行_且一般退款被擋()
    {
        var t = await CreateFundedAsync();
        _screening.Hit = true;

        await Dispatch(t);

        Assert.Equal(CrossBorderTransferStatus.ComplianceHold, t.Status);
        Assert.Empty(_bank.SubmittedReferences);

        var refund = await new RequestCrossBorderRefundHandler(_transfers, _ledger, _uow)
            .Handle(new RequestCrossBorderRefundCommand(t.PublicId), default);
        Assert.False(refund.Success);
        Assert.Equal(CrossBorderTransferStatus.ComplianceHold, t.Status);
    }

    [Fact]
    public async Task 法遵裁決放行後可再轉出()
    {
        var t = await CreateFundedAsync();
        _screening.Hit = true;
        await Dispatch(t);
        _screening.Hit = false;

        await new ResolveComplianceHoldHandler(_transfers, _ledger, _uow)
            .Handle(new ResolveComplianceHoldCommand(t.PublicId, ComplianceDecision.Release), default);

        Assert.True((await Dispatch(t)).Success);
        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);
    }

    [Fact]
    public async Task 退匯只反轉階段二_客戶負債仍在_可重新轉出()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);

        await new ReturnCrossBorderTransferHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ReturnCrossBorderTransferCommand(t.PublicId, BankReturnReason.BeneficiaryAccountInvalid), default);

        Assert.Equal(CrossBorderTransferStatus.FundsReceived, t.Status);
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.FundsInTransit, "USD"));
        Assert.Equal(-31_500_000, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD"));
        Assert.True((await Dispatch(t)).Success);
    }

    [Fact]
    public async Task 客戶承擔退匯手續費後送達_客戶負債歸零且費用淨額為零()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);
        await new ReturnCrossBorderTransferHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ReturnCrossBorderTransferCommand(t.PublicId, BankReturnReason.BeneficiaryAccountInvalid, 2_500), default);
        Assert.True((await Dispatch(t)).Success);
        await new ConfirmCrossBorderDeliveryHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ConfirmCrossBorderDeliveryCommand(t.PublicId), default);

        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD"));
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.BankReturnFeeExpense, "USD"));
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.FundsInTransit, "USD"));
    }

    [Fact]
    public async Task 平台承擔退匯手續費_客戶負債不動_費用留在平台()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);
        await new ReturnCrossBorderTransferHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ReturnCrossBorderTransferCommand(t.PublicId, BankReturnReason.BankSideError, 2_500), default);

        Assert.Equal(-31_500_000, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD"));
        Assert.Equal(2_500, Net(_ledger.All, CrossBorderLedger.BankReturnFeeExpense, "USD"));
    }

    [Fact]
    public async Task 客戶承擔退匯手續費後改退款_只退剩餘資金_客戶負債歸零()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);
        await new ReturnCrossBorderTransferHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ReturnCrossBorderTransferCommand(t.PublicId, BankReturnReason.BeneficiaryAccountInvalid, 2_500), default);
        await new RequestCrossBorderRefundHandler(_transfers, _ledger, _uow)
            .Handle(new RequestCrossBorderRefundCommand(t.PublicId), default);
        await new CompleteCrossBorderRefundHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new CompleteCrossBorderRefundCommand(t.PublicId), default);

        Assert.Equal(CrossBorderTransferStatus.Refunded, t.Status);
        Assert.Equal(0, Net(_ledger.All, CrossBorderLedger.CustomerFundsLiability, "TWD"));
    }

    [Fact]
    public async Task 退匯手續費超過客戶剩餘資金_回失敗且不記任何分錄()
    {
        var t = await CreateFundedAsync();
        await Dispatch(t);
        int before = _ledger.All.Count();

        var result = await new ReturnCrossBorderTransferHandler(_transfers, _ledger, _uow, _clock)
            .Handle(new ReturnCrossBorderTransferCommand(t.PublicId, BankReturnReason.BeneficiaryAccountInvalid, 1_100_000), default);

        Assert.False(result.Success);
        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);
        Assert.Equal(before, _ledger.All.Count());
    }
}
