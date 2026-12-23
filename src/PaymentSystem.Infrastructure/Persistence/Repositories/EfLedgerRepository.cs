using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// ILedgerRepository 的 EF Core 實作。
/// **不呼叫 SaveChanges**（2026-09-11 改）——提交由 IUnitOfWork 負責，
/// 這樣 payment 狀態改變與分錄寫入才會在同一個資料庫交易裡。
/// 也不需要 lock：原子性由那個交易保證，那正是 InMemoryLedgerRepository 裡的 lock 手動模擬的東西。
/// </summary>
public class EfLedgerRepository(PaymentSystemDbContext db) : ILedgerRepository
{
    public LedgerTransaction? GetById(long transactionId)
    {
        return db.LedgerTransactions
            .Include(t => t.Entries)
            .FirstOrDefault(t => t.Id == transactionId);
    }

    public IReadOnlyList<LedgerEntry> GetEntriesByTransactionId(long transactionId)
    {
        return db.LedgerEntries
            .Where(e => e.TransactionId == transactionId)
            .ToList();
    }

    public void Add(LedgerTransaction transaction)
    {
        // 分錄跟著聚合根一起進 change tracker，不必、也不該分開加。
        db.LedgerTransactions.Add(transaction);
    }

    public void Discard(LedgerTransaction transaction)
    {
        // 分錄跟著聚合根一起加進來的，撤銷也要一起撤銷，否則子物件還留著 Added 狀態，
        // 下一次 SaveChanges 照樣會嘗試把它們插進去。
        // EF 解除追蹤時會同步移除導覽集合中的分錄，先複製以避免列舉中修改集合。
        foreach (var entry in transaction.Entries.ToArray())
        {
            db.Entry(entry).State = EntityState.Detached;
        }

        db.Entry(transaction).State = EntityState.Detached;
    }

    public async Task<long> GetAccountBalanceAsync(string accountId, string currency, long? merchantId = null)
    {
        IQueryable<LedgerEntry> scoped = db.LedgerEntries
            .Where(e => e.AccountId == accountId && e.Currency == currency);

        if (merchantId is not null)
        {
            scoped = scoped.Where(e => e.MerchantId == merchantId);
        }

        long credit = await scoped
            .Where(e => e.Direction == LedgerDirection.Credit)
            .SumAsync(e => (long?)e.AmountMinorUnit) ?? 0;

        long debit = await scoped
            .Where(e => e.Direction == LedgerDirection.Debit)
            .SumAsync(e => (long?)e.AmountMinorUnit) ?? 0;

        return credit - debit;
    }
}
