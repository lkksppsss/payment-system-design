using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Reconciliation;

/// <summary>
/// 人工覆核佇列的一筆差異（design/06-reconciliation.md）。
/// 對帳批次只**寫入**，不自動修正 <c>Payment</c>／<c>LedgerTransaction</c>——見該份設計文件
/// 第4欄失敗模式表：自動覆蓋會繞過狀態機轉換與分錄借貸平衡的保護，或吃掉一個可能的真實 bug。
/// </summary>
public class ReconciliationDiscrepancy
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0。這張表只在內部使用，不建 PublicId。</summary>
    public long Id { get; private set; }

    /// <summary>對應的 Payment。<see cref="DiscrepancyType.RemoteOnly"/> 時可能是 null——
    /// PSP 報表提到的交易，我方完全沒有對應紀錄。</summary>
    public long? PaymentId { get; private set; }

    /// <summary>對帳的 join key，PSP 核發的交易參考號。</summary>
    public string PspTransactionId { get; private set; } = string.Empty;

    public DiscrepancyType Type { get; private set; }

    /// <summary>我方認為的金額。<see cref="DiscrepancyType.RemoteOnly"/> 時為 null——我方沒有紀錄可比。</summary>
    public long? ExpectedAmountMinorUnit { get; private set; }

    /// <summary>PSP 報表上的金額。<see cref="DiscrepancyType.LocalOnly"/> 時為 null——報表上根本沒有這筆。</summary>
    public long? ActualAmountMinorUnit { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    /// <summary>哪一批次（哪天的報表）發現的。跟 <see cref="PspTransactionId"/>／<see cref="Type"/>
    /// 一起組成 UNIQUE 鍵（見 ReconciliationDiscrepancyConfiguration）——批次重跑不會寫出重複記錄，
    /// 呼應冪等鍵＋DB UNIQUE constraint 那一套機制。</summary>
    public DateOnly ReconciliationBatchDate { get; private set; }

    public ReconciliationDiscrepancyStatus Status { get; private set; } = ReconciliationDiscrepancyStatus.Open;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public string? ResolutionNotes { get; private set; }

    private ReconciliationDiscrepancy() { } // EF Core

    private ReconciliationDiscrepancy(
        long? paymentId,
        string pspTransactionId,
        DiscrepancyType type,
        long? expectedAmountMinorUnit,
        long? actualAmountMinorUnit,
        string currency,
        DateOnly reconciliationBatchDate,
        DateTimeOffset createdAt)
    {
        PaymentId = paymentId;
        PspTransactionId = pspTransactionId;
        Type = type;
        ExpectedAmountMinorUnit = expectedAmountMinorUnit;
        ActualAmountMinorUnit = actualAmountMinorUnit;
        Currency = currency;
        ReconciliationBatchDate = reconciliationBatchDate;
        CreatedAt = createdAt;
    }

    /// <summary>我方顯示 Captured，主動查詢 PSP 後仍然確認查無此筆（不是單純報表未到齊）。</summary>
    public static ReconciliationDiscrepancy LocalOnly(
        long paymentId, string pspTransactionId, Money expectedAmount, DateOnly batchDate, DateTimeOffset createdAt) =>
        new(paymentId, pspTransactionId, DiscrepancyType.LocalOnly, expectedAmount.MinorUnit, null, expectedAmount.Currency, batchDate, createdAt);

    /// <summary>PSP 報表有這筆，我方找不到對應的 Captured 付款。</summary>
    public static ReconciliationDiscrepancy RemoteOnly(
        string pspTransactionId, Money actualAmount, DateOnly batchDate, DateTimeOffset createdAt) =>
        new(null, pspTransactionId, DiscrepancyType.RemoteOnly, null, actualAmount.MinorUnit, actualAmount.Currency, batchDate, createdAt);

    /// <summary>兩邊都有對應紀錄，金額對不上。</summary>
    public static ReconciliationDiscrepancy AmountMismatch(
        long paymentId, string pspTransactionId, Money expectedAmount, Money actualAmount, DateOnly batchDate, DateTimeOffset createdAt) =>
        new(paymentId, pspTransactionId, DiscrepancyType.AmountMismatch, expectedAmount.MinorUnit, actualAmount.MinorUnit, actualAmount.Currency, batchDate, createdAt);

    /// <summary>
    /// 維運人員覆核完成。**這個方法本身不判斷該做什麼修正動作**——真的要修正時，
    /// 走既有的合法路徑（如重新呼叫 capture／退款 API），不是在這裡直接改 Payment。
    /// 這裡只記錄「已經有人看過、結論是什麼」，是稽核軌跡，不是修正動作本身。
    /// </summary>
    public void Resolve(string notes, DateTimeOffset? resolvedAt = null)
    {
        Status = ReconciliationDiscrepancyStatus.Resolved;
        ResolutionNotes = notes;
        ResolvedAt = resolvedAt ?? DateTimeOffset.UtcNow;
    }
}
