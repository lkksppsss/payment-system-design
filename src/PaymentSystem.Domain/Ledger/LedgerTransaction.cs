namespace PaymentSystem.Domain.Ledger;

/// <summary>
/// 一組 <see cref="LedgerEntry"/> 共同的財務事件身分（現實世界叫 Journal），
/// 也是 Ledger 這一側的 **Aggregate Root**（2026-09-11 從單純的資料類別升級）。
///
/// SourceType/SourceId 是多型參照——目前唯一來源是 Payment，之後若加入撥款/調整等來源，
/// 不需要改表結構，代價是資料庫層無法對 SourceId 設真正的外鍵約束，正確性靠應用層保證。
///
/// **為什麼要升成聚合根**：重整前借貸相等只寫在註解裡，<c>AddEntries</c> 收到不平的分錄照寫；
/// 而且這張表有 schema、有 migration、有 DbSet，卻**全系統沒有一行 code 寫入它**，
/// 分錄可以變孤兒。現在唯一的建立入口是 <see cref="Create"/>，它不通過就沒有物件，
/// **不平的帳在型別層就造不出來**——應用層與資料庫層都不必再重複檢查一次。
/// </summary>
public class LedgerTransaction
{
    /// <summary>內部主鍵：SQL Server bigint IDENTITY，存檔前為 0。這張表只在內部使用，不建 PublicId。</summary>
    public long Id { get; private set; }

    public string SourceType { get; private set; } = string.Empty; // 例如 "Payment"

    public long SourceId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;

    private readonly List<LedgerEntry> _entries = [];

    public IReadOnlyList<LedgerEntry> Entries => _entries;

    private LedgerTransaction() { } // EF Core

    /// <summary>
    /// 建立一筆平帳的財務事件。不平就丟 <see cref="UnbalancedLedgerTransactionException"/>。
    ///
    /// 平衡規則＝**每個幣別各自平衡**（Σ Debit == Σ Credit per currency），不是全域加總。
    /// 跨幣別的換匯要透過一對 FX position 科目把兩邊各自接平，殘留在該科目的餘額就是匯兌損益
    /// ——匯差不是算出來的，是記出來的（單元 9b）。
    /// </summary>
    public static LedgerTransaction Create(
        string sourceType,
        long sourceId,
        IReadOnlyCollection<LedgerEntry> entries,
        DateTimeOffset? createdAt = null)
    {
        if (string.IsNullOrWhiteSpace(sourceType))
        {
            throw new ArgumentException("一定要指明這筆帳從哪來", nameof(sourceType));
        }

        if (entries.Count < 2)
        {
            throw new UnbalancedLedgerTransactionException(
                $"複式記帳至少要有借貸兩筆，收到 {entries.Count} 筆。");
        }

        EnsureBalancedPerCurrency(entries);

        var transaction = new LedgerTransaction
        {
            SourceType = sourceType,
            SourceId = sourceId,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
        };

        // 不在這裡指派 TransactionId：Id 由 DB 產生（存檔前為 0），分錄的 TransactionId
        // 由 EF 依 Entries 導覽在 SaveChanges 時回填（2026-10-21 ID 遷移）。
        foreach (var entry in entries)
        {
            transaction._entries.Add(entry);
        }

        return transaction;
    }

    private static void EnsureBalancedPerCurrency(IReadOnlyCollection<LedgerEntry> entries)
    {
        foreach (var group in entries.GroupBy(e => e.Currency, StringComparer.Ordinal))
        {
            decimal debit = group.Where(e => e.Direction == LedgerDirection.Debit).Sum(e => (decimal)e.AmountMinorUnit);
            decimal credit = group.Where(e => e.Direction == LedgerDirection.Credit).Sum(e => (decimal)e.AmountMinorUnit);

            if (debit != credit)
            {
                throw new UnbalancedLedgerTransactionException(
                    $"{group.Key} 這個幣別不平：借方 {debit}、貸方 {credit}，差 {debit - credit}。" +
                    "跨幣別不會互相補平——每個幣別各自平衡，換匯要走 FX position 科目。");
            }
        }
    }
}

/// <summary>借貸不平＝程式算錯，不是使用者輸入錯誤，所以用例外而不是 Result。</summary>
public class UnbalancedLedgerTransactionException(string message) : InvalidOperationException(message);
