using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Payments;

/// <summary>
/// 支付物件（Aggregate Root）。狀態機定義見 design/02-payment-state-machine.md。
/// </summary>
public class Payment
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0；只在內部（外鍵、join）使用，不對外輸出。</summary>
    public long Id { get; private set; }

    /// <summary>對外識別（API 路由／DTO／webhook）：建構時隨機產生、建立後不可變，DB 唯一索引。不可被枚舉。</summary>
    public Guid PublicId { get; private set; } = Guid.NewGuid();

    /// <summary>
    /// 這筆付款屬於哪個商家（見 <c>Merchants.Merchant</c> 類別註解的翻案理由）。
    /// 這是目前系統裡唯一知道「這筆錢屬於誰」的地方，`PayoutRequest`／`LedgerEntry` 的
    /// `MerchantId` 都是從這裡冗餘掛出去的（分錄那份是因為 Payout 分錄沒有 PaymentId 可 join）。
    /// </summary>
    public long MerchantId { get; private set; }

    /// <summary>
    /// 整數、該幣別最小單位（見 ADR-001）。建立後不可變——目前系統沒有「改金額」的用例，
    /// 部分退款/調整金額若未來需要，屬於新的分錄而非改這個欄位。
    /// </summary>
    public long AmountMinorUnit { get; private set; }

    /// <summary>
    /// 我方向商家收的手續費（2026-08-28 決策：我方自訂商家費率，建立當下就算好寫入，
    /// 不是 capture 當下問 PSP；比照 Stripe Connect 的 application_fee_amount）。
    /// **這不是 PSP 跟我方收的成本**——那是另一組科目，目前模型還沒有。
    /// </summary>
    public long FeeAmountMinorUnit { get; private set; }

    /// <summary>ISO 4217 幣別代碼（如 "TWD"／"JPY"）。金額與手續費共用。</summary>
    public string Currency { get; private set; } = string.Empty;

    /// <summary>
    /// PSP 核發的交易參考號（design/06-reconciliation.md）——對帳比對 PSP 結算報表的
    /// join key，我方內部的 <see cref="Id"/> 對 PSP 沒有意義。**已知缺口**：這個系統目前沒有
    /// 獨立的「授權（Authorize）」API 端點（PSP 通常在授權當下就核發這個 ID），現況下建構子
    /// 是唯一存在的建立時機點，先在這裡收，不是刻意選在這裡，是目前唯一能收的地方。
    /// </summary>
    public string PspTransactionId { get; private set; } = string.Empty;

    /// <summary>
    /// 對帳分桶編號（2026-10-21，design/07-reconciliation-scale.md）：<c>hash(PspTransactionId) % 64</c>，
    /// 建構時算好並持久化（<see cref="PspTransactionId"/> 建構後不變，所以這欄也不變）。
    /// 對帳批次按桶撈資料，不載入整天全部交易。
    /// </summary>
    public int PspBucket { get; private set; }

    public PaymentStatus Status { get; private set; } = PaymentStatus.Created;
    public string? HoldReason { get; private set; }
    public bool IsOnHold { get; private set; }

    /// <summary>
    /// 授權成立的時間（2026-09-18，補 <c>Voided</c> 過期釋放缺口）。跟 <see cref="CapturedAt"/>
    /// 同一種需求——排程要圈出「授權超過 N 天還沒 capture」的候選集合，只看 <see cref="Status"/>
    /// 不夠，還要知道是什麼時候變成 Authorized 的。
    /// </summary>
    public DateTimeOffset? AuthorizedAt { get; private set; }

    /// <summary>
    /// 樂觀並發權杖（2026-09-14，）。任何欄位異動都會跳號——刻意不拿 <see cref="Status"/>
    /// 本身當權杖，因為那只抓得到「Status 被改」的競態，漏接 <see cref="SetOnHold"/> 這類跟 capture
    /// 同時發生、卻不動 Status 的並發（見 design/04-concurrent-capture-protection.md）。
    /// 這個權杖同時保護 <see cref="TryReserveRefund"/>（沿用同一套 CAS 機制）。
    /// </summary>
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>
    /// 已退款累計金額（design/05-refund.md）。**不是布林**——部分退款需要知道
    /// 「已經退了多少」才能算出「還能再退多少」。<see cref="TryReserveRefund"/> 在 Refund 建立成
    /// Pending 的當下就佔用額度（防的是兩筆都還在 Pending 時並發加總超額），不是等 Refund
    /// 變 Succeeded 才計入；Refund 轉 Failed 時要對稱呼叫 <see cref="ReleaseRefundReservation"/>。
    /// </summary>
    public long AmountRefundedMinorUnit { get; private set; }

    /// <summary>
    /// 請款完成的時間。對帳批次靠這個欄位圈出「這一批該跟哪天的 PSP 報表比對」
    /// 的候選集合（見 design/06-reconciliation.md）——只認 <see cref="Status"/> 不夠，
    /// 同一個 Captured 狀態可能是今天 capture 也可能是上個月 capture 的。
    /// </summary>
    public DateTimeOffset? CapturedAt { get; private set; }

    /// <summary>付款總額。</summary>
    public Money Amount => new(AmountMinorUnit, Currency);

    /// <summary>我方手續費。</summary>
    public Money Fee => new(FeeAmountMinorUnit, Currency);

    /// <summary>扣掉手續費後、實際要付給商家的金額。</summary>
    public Money MerchantNet => Amount - Fee;

    /// <summary>已退款累計金額。</summary>
    public Money AmountRefunded => new(AmountRefundedMinorUnit, Currency);

    private Payment() { } // EF Core

    /// <summary>
    /// 唯一的建構方式：狀態固定從 Created 起跳，金額/幣別/手續費建立時就決定、之後不變。
    /// 測試若需要其他狀態的 Payment，走 PaymentSystem.Tests/TestKit 的 PaymentBuilder
    /// 沿合法轉換路徑推過去——領域模型不為測試開後門。
    /// </summary>
    public Payment(long merchantId, Money amount, Money fee, string pspTransactionId)
    {
        if (merchantId <= 0)
        {
            throw new ArgumentException("MerchantId 不可為空", nameof(merchantId));
        }

        if (!amount.IsPositive)
        {
            throw new ArgumentException($"付款金額必須為正數（收到 {amount}）", nameof(amount));
        }

        if (fee.Currency != amount.Currency)
        {
            // Money 的運算子本身也會擋，但在這裡先擋能給出更清楚的錯誤訊息。
            throw new ArgumentException(
                $"手續費幣別（{fee.Currency}）必須跟付款幣別（{amount.Currency}）一致", nameof(fee));
        }

        if (fee.MinorUnit < 0 || fee.MinorUnit > amount.MinorUnit)
        {
            throw new ArgumentException($"手續費不可為負、也不可大於付款金額（{fee} vs {amount}）", nameof(fee));
        }

        if (string.IsNullOrWhiteSpace(pspTransactionId))
        {
            throw new ArgumentException("PspTransactionId 不可為空——對帳批次靠它比對 PSP 報表", nameof(pspTransactionId));
        }

        MerchantId = merchantId;
        AmountMinorUnit = amount.MinorUnit;
        FeeAmountMinorUnit = fee.MinorUnit;
        Currency = amount.Currency;
        PspTransactionId = pspTransactionId;
        PspBucket = Reconciliation.ReconciliationBuckets.For(pspTransactionId);
    }

    /// <summary>
    /// 嘗試轉換到目標狀態。合法轉換才會真的改變 Status 並回傳 true；
    /// 不合法的轉換（不在狀態圖上的邊）回傳 false，Status 維持不變。
    /// </summary>
    public bool TryTransitionTo(PaymentStatus target, DateTimeOffset? occurredAt = null)
    {
        switch (target)
        {
            case PaymentStatus.Authorized:
                if (Status == PaymentStatus.Created)
                {
                    Status = target;
                    AuthorizedAt = occurredAt ?? DateTimeOffset.UtcNow;
                    return true;
                }
                break;
            case PaymentStatus.Captured:
                if (Status == PaymentStatus.Authorized && !IsOnHold)
                {
                    Status = target;
                    CapturedAt = occurredAt ?? DateTimeOffset.UtcNow;
                    return true;
                }
                break;
            case PaymentStatus.Voided:
                if (Status == PaymentStatus.Authorized && !IsOnHold)
                {
                    Status = target;
                    return true;
                }
                break;
            case PaymentStatus.Failed:
                if (Status != PaymentStatus.Captured &&
                    Status != PaymentStatus.Voided)
                {
                    Status = target;
                    IsOnHold = false;
                    return true;
                }
                break;
            default:
                // 目前只剩 Created 會落到這裡：它是起始狀態，狀態圖上沒有任何一條邊指回它。
                break;
        }
        return false;
    }

    /// <summary>
    /// 系統自己判定授權過期而取消（2026-10-21，design/07-authorization-expiry-scale.md 決策 B）。
    /// 跟 <c>TryTransitionTo(Voided)</c> 的差別：**不受 <see cref="IsOnHold"/> 限制**——授權效期是發卡行端的
    /// 時間限制，與我方是否凍結無關，過期後本來就 capture 不了；作廢未 capture 的授權不移動資金，只釋放額度。
    /// 使用者／商家主動 void 仍走 <c>TryTransitionTo(Voided)</c>，凍結中維持被擋。
    /// <see cref="IsOnHold"/>／<see cref="HoldReason"/> 原樣保留當稽核紀錄（AML 案件本身仍照常進行）。
    /// </summary>
    public bool TryExpire()
    {
        if (Status != PaymentStatus.Authorized)
        {
            return false;
        }

        Status = PaymentStatus.Voided;
        return true;
    }

    public bool SetOnHold(bool onHold, string holdReason)
    {
        if (Status == PaymentStatus.Authorized ||
            Status == PaymentStatus.Captured)
        {
            IsOnHold = onHold;
            HoldReason = holdReason;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 嘗試佔用退款額度。呼叫端要在建立 <see cref="Refunds.Refund"/> 的
    /// 同一個 SaveChanges 裡一併儲存這筆異動——<see cref="RowVersion"/> 的 CAS 檢查會保護
    /// 「兩筆退款都還在 Pending、加總超額」這個並發場景（見 design/05-refund.md 時序圖）。
    /// 只有 <see cref="PaymentStatus.Captured"/> 的付款才能退款；未 capture 的取消走 Voided。
    /// </summary>
    public bool TryReserveRefund(Money amount)
    {
        if (Status != PaymentStatus.Captured)
        {
            return false;
        }

        if (amount.Currency != Currency || !amount.IsPositive)
        {
            return false;
        }

        // 先確認已佔用額度在範圍內，再以剩餘額度比較，避免加總溢位。
        if (AmountRefundedMinorUnit < 0 || AmountRefundedMinorUnit > AmountMinorUnit ||
            amount.MinorUnit > AmountMinorUnit - AmountRefundedMinorUnit)
        {
            return false;
        }

        AmountRefundedMinorUnit = checked(AmountRefundedMinorUnit + amount.MinorUnit);
        return true;
    }

    /// <summary>Refund 轉 Failed 時對稱歸還額度，讓這筆額度能被重新使用。</summary>
    public void ReleaseRefundReservation(Money amount)
    {
        if (amount.Currency != Currency || !amount.IsPositive || amount.MinorUnit > AmountRefundedMinorUnit)
        {
            throw new InvalidOperationException("釋放金額必須同幣別、為正數且不得超過已佔用額度。");
        }

        AmountRefundedMinorUnit -= amount.MinorUnit;
    }
}
