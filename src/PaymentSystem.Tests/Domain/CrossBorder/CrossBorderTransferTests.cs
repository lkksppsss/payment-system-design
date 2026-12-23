using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Tests.Domain.CrossBorder;

public class CrossBorderTransferTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Validity = TimeSpan.FromMinutes(30);

    // 收款方要收到 10,000.00 USD（1,000,000 最小單位），匯率 31.5 → 付款方需付 31,500,000 TWD 最小單位。
    private static CrossBorderTransfer FixedReceive(long tolerance = 0) =>
        CrossBorderTransfer.CreateFixedReceive(new Money(1_000_000, "USD"), "TWD", 31.5m, Validity, tolerance, Now);

    [Fact]
    public void 參考編號由PublicId決定且穩定()
    {
        var t = FixedReceive();
        Assert.Equal("XB-" + t.PublicId.ToString("N"), t.BankReference);
    }

    [Fact]
    public void 固定收到_鎖匯內付足額_進FundsReceived()
    {
        var t = FixedReceive();
        var outcome = t.ReceiveFunds(new Money(31_500_000, "TWD"), 32m, Now + TimeSpan.FromMinutes(5));
        Assert.Equal(FundsReceiveOutcome.Accepted, outcome);
        Assert.Equal(CrossBorderTransferStatus.FundsReceived, t.Status);
    }

    [Fact]
    public void 固定收到_鎖匯過期且匯率變差_進AwaitingTopUp_不能少轉()
    {
        var t = FixedReceive();
        // 過期後新匯率 31.8 → 需要 31,800,000，只收到 31,500,000，差 300,000，容忍帶 0。
        var outcome = t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(31));
        Assert.Equal(FundsReceiveOutcome.AwaitingTopUp, outcome);
        Assert.Equal(CrossBorderTransferStatus.AwaitingTopUp, t.Status);
        Assert.Equal(300_000, t.Shortfall.MinorUnit);
        Assert.Equal(1_000_000, t.TargetAmountMinorUnit); // 收款方金額不變
    }

    [Fact]
    public void 固定收到_差額在容忍帶內由平台吸收()
    {
        var t = FixedReceive(tolerance: 500_000);
        var outcome = t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(31));
        Assert.Equal(FundsReceiveOutcome.Accepted, outcome);
    }

    [Fact]
    public void 補差額後進FundsReceived()
    {
        var t = FixedReceive();
        t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(31));
        var outcome = t.ReceiveFunds(new Money(300_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(40));
        Assert.Equal(FundsReceiveOutcome.Accepted, outcome);
        Assert.Equal(CrossBorderTransferStatus.FundsReceived, t.Status);
    }

    [Fact]
    public void 固定付出_鎖匯過期就重算_少轉但成立()
    {
        var t = CrossBorderTransfer.CreateFixedPay(new Money(31_500_000, "TWD"), "USD", 31.5m, Validity, Now);
        Assert.Equal(1_000_000, t.TargetAmountMinorUnit);

        var outcome = t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(31));

        Assert.Equal(FundsReceiveOutcome.Accepted, outcome);
        Assert.Equal(990_566, t.TargetAmountMinorUnit); // floor(31,500,000 / 31.8)
    }

    [Fact]
    public void 已進退款的單_補款回報LateAfterRefund_不改狀態()
    {
        var t = FixedReceive();
        t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(31)); // AwaitingTopUp
        Assert.True(t.TryRequestRefund());

        var outcome = t.ReceiveFunds(new Money(300_000, "TWD"), 31.8m, Now + TimeSpan.FromMinutes(70));

        Assert.Equal(FundsReceiveOutcome.LateAfterRefund, outcome);
        Assert.Equal(CrossBorderTransferStatus.RefundPending, t.Status);
    }

    [Fact]
    public void ComplianceHold不能走一般退款路徑()
    {
        var t = ReadyToSend();
        Assert.True(t.TryPlaceComplianceHold("hit"));

        Assert.False(t.TryRequestRefund());
        Assert.True(t.TryResolveHoldAsRefund()); // 只有法遵裁決能退
    }

    [Fact]
    public void 在途中不能申請退款()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        Assert.False(t.TryRequestRefund());
    }

    [Fact]
    public void 退匯回到FundsReceived_手續費依原因碼歸責()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        Assert.True(t.TryReturnFromBank(BankReturnReason.PlatformDataError));

        Assert.Equal(CrossBorderTransferStatus.FundsReceived, t.Status);
        Assert.Equal(FeeBearer.Platform, t.LastReturnFeeBearer);
        Assert.Equal(FeeBearer.Customer, CrossBorderTransfer.FeeBearerFor(BankReturnReason.BeneficiaryAccountInvalid));
    }

    [Fact]
    public void timeout是結果未知_沒有查詢介面時標記人工覆核()
    {
        var t = ReadyToSend();
        Assert.True(t.TryMarkOutcomeUnknown(queryable: false));
        Assert.Equal(CrossBorderTransferStatus.OutcomeUnknown, t.Status);
        Assert.True(t.NeedsManualReview);
    }

    [Fact]
    public void 三階段分錄各自平衡_且送達後在途款項歸零()
    {
        var t = ReadyToSend();
        var received = CrossBorderLedger.FundsReceived(t, t.Received);
        var dispatched = CrossBorderLedger.Dispatched(t);
        var delivered = CrossBorderLedger.Delivered(t);

        long InTransit(string ccy) => new[] { dispatched, delivered }
            .SelectMany(x => x.Entries)
            .Where(e => e.AccountId == CrossBorderLedger.FundsInTransit && e.Currency == ccy)
            .Sum(e => e.Direction == LedgerDirection.Debit ? e.AmountMinorUnit : -e.AmountMinorUnit);

        Assert.Equal(0, InTransit("USD"));
        Assert.Equal(2, received.Entries.Count);
        Assert.Equal(4, delivered.Entries.Count);
    }

    [Fact]
    public void 退匯分錄只反轉階段二()
    {
        var t = ReadyToSend();
        var dispatched = CrossBorderLedger.Dispatched(t);
        var returned = CrossBorderLedger.ReturnedFromBank(t);

        Assert.DoesNotContain(returned.Entries, e => e.AccountId == CrossBorderLedger.CustomerFundsLiability);
        long net = dispatched.Entries.Concat(returned.Entries)
            .Where(e => e.AccountId == CrossBorderLedger.FundsInTransit)
            .Sum(e => e.Direction == LedgerDirection.Debit ? e.AmountMinorUnit : -e.AmountMinorUnit);
        Assert.Equal(0, net);
    }

    // 退匯手續費：銀行扣 25.00 USD（2,500 最小單位）；匯率 31.5 → 客戶承擔時換成 78,750 TWD 最小單位。
    [Fact]
    public void 客戶承擔的退匯手續費_依匯率換成來源幣別並累計()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        Assert.True(t.TryReturnFromBank(BankReturnReason.BeneficiaryAccountInvalid, 2_500));

        Assert.Equal(FeeBearer.Customer, t.LastReturnFeeBearer);
        Assert.Equal(2_500, t.LastReturnFeeTargetMinorUnit);
        Assert.Equal(78_750, t.LastReturnFeeChargedSourceMinorUnit);
        Assert.Equal(31_500_000 - 78_750, t.NetCustomerFunds.MinorUnit);
    }

    [Fact]
    public void 平台承擔的退匯手續費_不向客戶收()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        Assert.True(t.TryReturnFromBank(BankReturnReason.BankSideError, 2_500));

        Assert.Equal(FeeBearer.Platform, t.LastReturnFeeBearer);
        Assert.Equal(0, t.LastReturnFeeChargedSourceMinorUnit);
        Assert.Equal(31_500_000, t.NetCustomerFunds.MinorUnit);
    }

    [Fact]
    public void 退匯手續費超過客戶剩餘資金_拒絕且狀態不變()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        Assert.Throws<ArgumentException>(() => t.TryReturnFromBank(BankReturnReason.BeneficiaryAccountInvalid, 1_100_000));
        Assert.Equal(CrossBorderTransferStatus.InTransit, t.Status);
    }

    [Fact]
    public void 退匯手續費分錄_平台承擔留下費用_客戶承擔淨額為零且兩幣別各自平衡()
    {
        long Net(LedgerTransaction tx, string account, string ccy) => tx.Entries
            .Where(e => e.AccountId == account && e.Currency == ccy)
            .Sum(e => e.Direction == LedgerDirection.Debit ? e.AmountMinorUnit : -e.AmountMinorUnit);

        var platform = ReadyToSend();
        platform.TryMarkInTransit();
        platform.TryReturnFromBank(BankReturnReason.PlatformDataError, 2_500);
        var platformFee = CrossBorderLedger.ReturnFee(platform)!;
        Assert.Equal(2_500, Net(platformFee, CrossBorderLedger.BankReturnFeeExpense, "USD"));
        Assert.Equal(-2_500, Net(platformFee, CrossBorderLedger.Bank, "USD"));
        Assert.Equal(2, platformFee.Entries.Count);

        var customer = ReadyToSend();
        customer.TryMarkInTransit();
        customer.TryReturnFromBank(BankReturnReason.BeneficiaryAccountInvalid, 2_500);
        var customerFee = CrossBorderLedger.ReturnFee(customer)!;
        Assert.Equal(0, Net(customerFee, CrossBorderLedger.BankReturnFeeExpense, "USD"));
        Assert.Equal(78_750, Net(customerFee, CrossBorderLedger.CustomerFundsLiability, "TWD"));
        Assert.Equal(4 + 2, customerFee.Entries.Count);
    }

    [Fact]
    public void 沒有退匯手續費就不產生分錄()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        t.TryReturnFromBank(BankReturnReason.BeneficiaryAccountInvalid);
        Assert.Null(CrossBorderLedger.ReturnFee(t));
    }

    [Fact]
    public void 送達沖掉的負債是扣除已收回手續費後的淨額()
    {
        var t = ReadyToSend();
        t.TryMarkInTransit();
        t.TryReturnFromBank(BankReturnReason.BeneficiaryAccountInvalid, 2_500);
        t.TryMarkInTransit();
        t.TryConfirmDelivered(Now);

        var delivered = CrossBorderLedger.Delivered(t);
        var liabilityDebit = delivered.Entries.Single(e => e.AccountId == CrossBorderLedger.CustomerFundsLiability);
        Assert.Equal(31_500_000 - 78_750, liabilityDebit.AmountMinorUnit);
    }

    private static CrossBorderTransfer ReadyToSend()
    {
        var t = FixedReceive();
        t.ReceiveFunds(new Money(31_500_000, "TWD"), 31.5m, Now);
        return t;
    }
}
