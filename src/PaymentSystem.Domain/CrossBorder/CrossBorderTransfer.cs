using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.CrossBorder;

/// <summary>
/// B2B 跨境出款（design/09-cross-border-payout-diff.md）。預置資金模型：TWD 進來、USD 從海外帳戶出去，錢不過境。
///
/// 匯率一律用「來源幣別最小單位 ÷ 目標幣別最小單位」的比值，假設兩幣別的最小單位位數相同（目前 TWD／USD 皆為 2 位）；
/// 新增位數不同的幣別（例如 JPY）前要先補換算，不然金額會差 100 倍。
///
/// 狀態轉移都是 TryXxx：合法才改狀態並回傳 true，跟 <see cref="Payouts.PayoutRequest"/> 同一個模式。
/// 記帳不在這裡——分錄由 <see cref="CrossBorderLedger"/> 依階段產生，handler 與狀態轉移同一個交易提交。
/// </summary>
public class CrossBorderTransfer
{
    /// <summary>內部主鍵：bigint IDENTITY，存檔前為 0。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別，建立後不可變。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    /// <summary>
    /// 送銀行用的穩定參考編號：同一筆出款**永遠同一個**，
    /// 由 PublicId 決定、建立後不可變，所以 Outbox 重送、人工重送都帶同一個編號，讓銀行去重。
    /// </summary>
    public string BankReference { get; private set; } = string.Empty;

    public TransferMode Mode { get; private set; }

    public string SourceCurrency { get; private set; } = string.Empty;

    public string TargetCurrency { get; private set; } = string.Empty;

    /// <summary>目前生效的匯率（來源最小單位 ÷ 目標最小單位）。鎖匯過期且重算時會被更新。</summary>
    public decimal Rate { get; private set; }

    public DateTimeOffset QuoteExpiresAt { get; private set; }

    /// <summary>收款方收到的金額（目標幣別）。固定收到＝建立時指定；固定付出＝入帳時依匯率算出。</summary>
    public long TargetAmountMinorUnit { get; private set; }

    /// <summary>需要付款方付多少（來源幣別）。</summary>
    public long RequiredSourceMinorUnit { get; private set; }

    /// <summary>累計已收（來源幣別）。</summary>
    public long ReceivedSourceMinorUnit { get; private set; }

    /// <summary>差額容忍帶（來源幣別，參數，由平台吸收）；固定收到少於需求但在帶內仍成立。</summary>
    public long ToleranceMinorUnit { get; private set; }

    public CrossBorderTransferStatus Status { get; private set; } = CrossBorderTransferStatus.Quoted;

    public int ReturnCount { get; private set; }

    public BankReturnReason? LastReturnReason { get; private set; }

    public FeeBearer? LastReturnFeeBearer { get; private set; }

    /// <summary>最近一次退匯銀行收的手續費（目標幣別最小單位）；平台承擔或沒收費時仍記錄，供稽核。</summary>
    public long LastReturnFeeTargetMinorUnit { get; private set; }

    /// <summary>最近一次退匯向客戶收回的手續費（來源幣別，依目前匯率換算）；平台承擔時為 0。</summary>
    public long LastReturnFeeChargedSourceMinorUnit { get; private set; }

    /// <summary>
    /// 累計已向客戶收回的退匯手續費（來源幣別）。這部分已經從客戶資金負債扣掉了，
    /// 所以後續送達與退款能處理的客戶資金是 <see cref="NetCustomerFunds"/>，不是 <see cref="Received"/>。
    /// </summary>
    public long ReturnFeeChargedSourceMinorUnit { get; private set; }

    public string? HoldReason { get; private set; }

    /// <summary>OutcomeUnknown 且銀行沒有查詢介面時為 true：只能人工覆核。</summary>
    public bool NeedsManualReview { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>樂觀並發權杖：防重複的銀行回報／入帳通知同時到達造成雙重入帳。</summary>
    public byte[] RowVersion { get; private set; } = [];

    public Money Target => new(TargetAmountMinorUnit, TargetCurrency);

    public Money Received => new(ReceivedSourceMinorUnit, SourceCurrency);

    /// <summary>扣掉已收回的退匯手續費後，客戶資金負債還剩多少（來源幣別）；送達沖負債與退款都以此為準。</summary>
    public Money NetCustomerFunds => new(ReceivedSourceMinorUnit - ReturnFeeChargedSourceMinorUnit, SourceCurrency);

    /// <summary>還差多少（來源幣別）；不會小於 0。</summary>
    public Money Shortfall => new(Math.Max(0, RequiredSourceMinorUnit - ReceivedSourceMinorUnit), SourceCurrency);

    private CrossBorderTransfer() { } // EF Core

    /// <summary>固定收到：收款方要收到 <paramref name="target"/>，付款方付 ceil(target × rate)。</summary>
    public static CrossBorderTransfer CreateFixedReceive(
        Money target, string sourceCurrency, decimal rate, TimeSpan quoteValidity,
        long toleranceMinorUnit, DateTimeOffset now)
    {
        Validate(target.Currency, sourceCurrency, rate, quoteValidity, toleranceMinorUnit);
        if (!target.IsPositive)
        {
            throw new ArgumentException($"收款金額必須為正數（收到 {target}）", nameof(target));
        }

        var transfer = new CrossBorderTransfer(TransferMode.FixedReceive, sourceCurrency, target.Currency, rate,
            quoteValidity, toleranceMinorUnit, now);
        transfer.TargetAmountMinorUnit = target.MinorUnit;
        transfer.RequiredSourceMinorUnit = SourceNeededFor(target.MinorUnit, rate);
        return transfer;
    }

    /// <summary>固定付出：付款方付 <paramref name="source"/>，收款方收到 floor(source ÷ rate)。</summary>
    public static CrossBorderTransfer CreateFixedPay(
        Money source, string targetCurrency, decimal rate, TimeSpan quoteValidity, DateTimeOffset now)
    {
        Validate(source.Currency, targetCurrency, rate, quoteValidity, 0);
        if (!source.IsPositive)
        {
            throw new ArgumentException($"付款金額必須為正數（收到 {source}）", nameof(source));
        }

        var transfer = new CrossBorderTransfer(TransferMode.FixedPay, source.Currency, targetCurrency, rate,
            quoteValidity, 0, now);
        transfer.TargetAmountMinorUnit = TargetFor(source.MinorUnit, rate);
        transfer.RequiredSourceMinorUnit = source.MinorUnit;
        return transfer;
    }

    private CrossBorderTransfer(TransferMode mode, string sourceCurrency, string targetCurrency,
        decimal rate, TimeSpan quoteValidity, long tolerance, DateTimeOffset now)
    {
        Mode = mode;
        SourceCurrency = sourceCurrency;
        TargetCurrency = targetCurrency;
        Rate = rate;
        QuoteExpiresAt = now + quoteValidity;
        ToleranceMinorUnit = tolerance;
        CreatedAt = now;
        BankReference = "XB-" + PublicId.ToString("N");
    }

    private static void Validate(string a, string b, decimal rate, TimeSpan validity, long tolerance)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            throw new ArgumentException("跨境出款來源與目標幣別不可相同");
        }

        if (rate <= 0)
        {
            throw new ArgumentException($"匯率必須為正數（收到 {rate}）", nameof(rate));
        }

        if (validity <= TimeSpan.Zero)
        {
            throw new ArgumentException("報價有效期間必須為正", nameof(validity));
        }

        if (tolerance < 0)
        {
            throw new ArgumentException("容忍帶不可為負", nameof(tolerance));
        }
    }

    private static long SourceNeededFor(long targetMinor, decimal rate) => (long)Math.Ceiling(targetMinor * rate);

    private static long TargetFor(long sourceMinor, decimal rate) => (long)Math.Floor(sourceMinor / rate);

    /// <summary>
    /// 入帳（銀行事實，無法拒收）。<paramref name="currentRate"/> 只有在鎖匯過期時才採用。
    /// 固定付出：過期就重算、少轉（收款方少收可成立）。
    /// 固定收到：過期就依新匯率重算需求，差額超過容忍帶 → <see cref="CrossBorderTransferStatus.AwaitingTopUp"/>，不能少轉。
    /// </summary>
    public FundsReceiveOutcome ReceiveFunds(Money received, decimal currentRate, DateTimeOffset now)
    {
        if (!string.Equals(received.Currency, SourceCurrency, StringComparison.Ordinal))
        {
            throw new ArgumentException($"入帳幣別 {received.Currency} 與來源幣別 {SourceCurrency} 不符", nameof(received));
        }

        if (!received.IsPositive)
        {
            throw new ArgumentException($"入帳金額必須為正數（收到 {received}）", nameof(received));
        }

        switch (Status)
        {
            case CrossBorderTransferStatus.Quoted:
                ReceivedSourceMinorUnit += received.MinorUnit;
                if (now > QuoteExpiresAt)
                {
                    Rate = currentRate;
                    if (Mode == TransferMode.FixedReceive)
                    {
                        RequiredSourceMinorUnit = SourceNeededFor(TargetAmountMinorUnit, Rate);
                    }
                }

                if (Mode == TransferMode.FixedPay)
                {
                    // 付多少就轉多少：依實際收到的金額與（可能已更新的）匯率算收款方收到多少。
                    RequiredSourceMinorUnit = ReceivedSourceMinorUnit;
                    TargetAmountMinorUnit = TargetFor(ReceivedSourceMinorUnit, Rate);
                    Status = CrossBorderTransferStatus.FundsReceived;
                    return FundsReceiveOutcome.Accepted;
                }

                return SettleFixedReceive();

            case CrossBorderTransferStatus.AwaitingTopUp:
                ReceivedSourceMinorUnit += received.MinorUnit;
                return SettleFixedReceive();

            case CrossBorderTransferStatus.RefundPending:
            case CrossBorderTransferStatus.Refunded:
                return FundsReceiveOutcome.LateAfterRefund;

            default:
                return FundsReceiveOutcome.Unexpected;
        }
    }

    private FundsReceiveOutcome SettleFixedReceive()
    {
        if (RequiredSourceMinorUnit - ReceivedSourceMinorUnit <= ToleranceMinorUnit)
        {
            Status = CrossBorderTransferStatus.FundsReceived;
            return FundsReceiveOutcome.Accepted;
        }

        Status = CrossBorderTransferStatus.AwaitingTopUp;
        return FundsReceiveOutcome.AwaitingTopUp;
    }

    /// <summary>9a／9c 階段②：指示轉出成功受理。FundsReceived 或（查詢證實已受理的）OutcomeUnknown → InTransit。</summary>
    public bool TryMarkInTransit()
    {
        if (Status is not (CrossBorderTransferStatus.FundsReceived or CrossBorderTransferStatus.OutcomeUnknown))
        {
            return false;
        }

        Status = CrossBorderTransferStatus.InTransit;
        NeedsManualReview = false;
        return true;
    }

    /// <summary>送出時 timeout：不是失敗，是「結果未知」。**不得自動重送**，先查詢。</summary>
    public bool TryMarkOutcomeUnknown(bool queryable)
    {
        if (Status != CrossBorderTransferStatus.FundsReceived)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.OutcomeUnknown;
        NeedsManualReview = !queryable;
        return true;
    }

    /// <summary>查詢證實銀行沒收到：回到 FundsReceived，可用同一個 <see cref="BankReference"/> 安全重送。</summary>
    public bool TryResolveUnknownAsNotSent()
    {
        if (Status != CrossBorderTransferStatus.OutcomeUnknown)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.FundsReceived;
        NeedsManualReview = false;
        return true;
    }

    /// <summary>階段③：供應商確認收到。</summary>
    public bool TryConfirmDelivered(DateTimeOffset now)
    {
        if (Status != CrossBorderTransferStatus.InTransit)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.Delivered;
        ResolvedAt = now;
        return true;
    }

    /// <summary>
    /// 退匯（return，不是爭議）：**只反轉階段②**，客戶資金負債不動，回到「錢已收、未付出」。
    /// 手續費歸責依原因碼，不一律客戶承擔。
    /// </summary>
    public bool TryReturnFromBank(BankReturnReason reason, long returnFeeTargetMinorUnit = 0)
    {
        if (Status != CrossBorderTransferStatus.InTransit)
        {
            return false;
        }

        if (returnFeeTargetMinorUnit < 0)
        {
            throw new ArgumentException("退匯手續費不可為負", nameof(returnFeeTargetMinorUnit));
        }

        FeeBearer bearer = FeeBearerFor(reason);

        // 客戶承擔：依目前匯率把目標幣別的費用換成來源幣別，從客戶資金負債扣回（無條件進位，平台不吃零頭）。
        long charged = bearer == FeeBearer.Customer ? SourceNeededFor(returnFeeTargetMinorUnit, Rate) : 0;
        if (charged > NetCustomerFunds.MinorUnit)
        {
            throw new ArgumentException("退匯手續費超過客戶剩餘資金，需人工處理", nameof(returnFeeTargetMinorUnit));
        }

        Status = CrossBorderTransferStatus.FundsReceived;
        ReturnCount++;
        LastReturnReason = reason;
        LastReturnFeeBearer = bearer;
        LastReturnFeeTargetMinorUnit = returnFeeTargetMinorUnit;
        LastReturnFeeChargedSourceMinorUnit = charged;
        ReturnFeeChargedSourceMinorUnit += charged;
        return true;
    }

    public static FeeBearer FeeBearerFor(BankReturnReason reason) =>
        reason == BankReturnReason.BeneficiaryAccountInvalid ? FeeBearer.Customer : FeeBearer.Platform;

    /// <summary>9d：轉出前篩查命中。錢已在我方帳戶，進凍結，退款路徑被擋。</summary>
    public bool TryPlaceComplianceHold(string reason)
    {
        if (Status != CrossBorderTransferStatus.FundsReceived)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.ComplianceHold;
        HoldReason = reason;
        return true;
    }

    /// <summary>法遵決定放行：回到 FundsReceived。</summary>
    public bool TryReleaseComplianceHold()
    {
        if (Status != CrossBorderTransferStatus.ComplianceHold)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.FundsReceived;
        HoldReason = null;
        return true;
    }

    /// <summary>
    /// 申請退款：只有 FundsReceived／AwaitingTopUp 可以（此時補款入口一併關閉，進終態前不可回頭）。
    /// **ComplianceHold 不可走這條**：合規命中不是一般失敗，要由法遵決定（<see cref="TryResolveHoldAsRefund"/>）。
    /// </summary>
    public bool TryRequestRefund()
    {
        if (Status is not (CrossBorderTransferStatus.FundsReceived or CrossBorderTransferStatus.AwaitingTopUp))
        {
            return false;
        }

        Status = CrossBorderTransferStatus.RefundPending;
        return true;
    }

    /// <summary>法遵評估後決定退回（命中的是誰、有無被制裁方權益，結論由法遵下）。</summary>
    public bool TryResolveHoldAsRefund()
    {
        if (Status != CrossBorderTransferStatus.ComplianceHold)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.RefundPending;
        return true;
    }

    public bool TryCompleteRefund(DateTimeOffset now)
    {
        if (Status != CrossBorderTransferStatus.RefundPending)
        {
            return false;
        }

        Status = CrossBorderTransferStatus.Refunded;
        ResolvedAt = now;
        return true;
    }
}
