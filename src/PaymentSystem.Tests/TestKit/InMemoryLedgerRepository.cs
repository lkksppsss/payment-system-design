using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// ILedgerRepository 的記憶體測試道具。正式執行路徑用的是 EfLedgerRepository；
/// 這個只給單元測試用，驗證併發/邏輯正確性不用碰真資料庫。
/// 這裡的 lock 手動模擬了真實環境中資料庫交易提供的原子性。
/// </summary>
public class InMemoryLedgerRepository : ILedgerRepository
{
    private readonly List<LedgerTransaction> _transactions = [];
    private readonly IdentitySequence _transactionIdentity = new();
    private readonly IdentitySequence _entryIdentity = new();

    /// <summary>測試用途：看目前記過哪些交易，不是 ILedgerRepository 契約的一部分。</summary>
    public IReadOnlyList<LedgerTransaction> All
    {
        get { lock (_transactions) { return _transactions.ToList(); } }
    }

    public LedgerTransaction? GetById(long transactionId)
    {
        lock (_transactions)
        {
            return _transactions.FirstOrDefault(t => t.Id == transactionId);
        }
    }

    public IReadOnlyList<LedgerEntry> GetEntriesByTransactionId(long transactionId)
    {
        lock (_transactions)
        {
            return _transactions
                .Where(t => t.Id == transactionId)
                .SelectMany(t => t.Entries)
                .ToList();
        }
    }

    public void Add(LedgerTransaction transaction)
    {
        lock (_transactions)
        {
            // 模擬 IDENTITY＋EF 導覽回填：交易與分錄各自在「存檔」時拿到 Id，
            // 分錄的 TransactionId 由交易的 Id 回填（正式路徑是 EF 依 Entries 導覽處理）。
            _transactionIdentity.AssignIfUnset(transaction);
            foreach (LedgerEntry entry in transaction.Entries)
            {
                _entryIdentity.AssignIfUnset(entry);
                IdentitySequence.SetProperty(entry, nameof(LedgerEntry.TransactionId), transaction.Id);
            }

            _transactions.Add(transaction);
        }
    }

    public void Discard(LedgerTransaction transaction)
    {
        lock (_transactions)
        {
            _transactions.Remove(transaction);
        }
    }

    public Task<long> GetAccountBalanceAsync(string accountId, string currency, long? merchantId = null)
    {
        lock (_transactions)
        {
            IEnumerable<LedgerEntry> entries = _transactions
                .SelectMany(t => t.Entries)
                .Where(e => e.AccountId == accountId && e.Currency == currency);

            if (merchantId is not null)
            {
                entries = entries.Where(e => e.MerchantId == merchantId);
            }

            long credit = entries.Where(e => e.Direction == LedgerDirection.Credit).Sum(e => e.AmountMinorUnit);
            long debit = entries.Where(e => e.Direction == LedgerDirection.Debit).Sum(e => e.AmountMinorUnit);

            return Task.FromResult(credit - debit);
        }
    }
}
