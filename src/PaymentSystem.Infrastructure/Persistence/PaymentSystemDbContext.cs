using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.CrossBorder;
using PaymentSystem.Domain.Disputes;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Outbox;
using PaymentSystem.Domain.Notifications;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Domain.Reconciliation;
using PaymentSystem.Domain.Refunds;
using PaymentSystem.Domain.Reserves;

namespace PaymentSystem.Infrastructure.Persistence;

/// <summary>
/// Payment ＋ Ledger（ADR-004 的 ChartOfAccount／LedgerTransaction／LedgerEntry）
/// ＋ IdempotencyRecord（ADR-003 的 request log，2026-09-11 落地）
/// ＋ 三張表：Refund／Dispute／ReserveHold（design/05-*.md）
/// ＋ ReconciliationDiscrepancy（design/06-reconciliation.md）。
/// 每張表的欄位設定拆在 Configurations/ 底下一表一檔。
/// </summary>
public class PaymentSystemDbContext(DbContextOptions<PaymentSystemDbContext> options, IActorContext actorContext) : DbContext(options)
{
    public DbSet<Merchant> Merchants => Set<Merchant>();
    public DbSet<ChartOfAccount> ChartOfAccounts => Set<ChartOfAccount>();
    public DbSet<LedgerTransaction> LedgerTransactions => Set<LedgerTransaction>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<Dispute> Disputes => Set<Dispute>();
    public DbSet<ReserveHold> ReserveHolds => Set<ReserveHold>();
    public DbSet<ReconciliationDiscrepancy> ReconciliationDiscrepancies => Set<ReconciliationDiscrepancy>();
    public DbSet<ReconciliationBucketRun> ReconciliationBucketRuns => Set<ReconciliationBucketRun>();
    public DbSet<PayoutRequest> PayoutRequests => Set<PayoutRequest>();
    public DbSet<PayoutReservation> PayoutReservations => Set<PayoutReservation>();
    public DbSet<CrossBorderTransfer> CrossBorderTransfers => Set<CrossBorderTransfer>();
    public DbSet<MerchantNotification> MerchantNotifications => Set<MerchantNotification>();

    // 稽核軌跡（design/08-audit-trail.md）：五個實體各一張狀態變更歷史表，只准 INSERT。
    public DbSet<PaymentHistory> PaymentHistories => Set<PaymentHistory>();
    public DbSet<PayoutHistory> PayoutHistories => Set<PayoutHistory>();
    public DbSet<RefundHistory> RefundHistories => Set<RefundHistory>();
    public DbSet<DisputeHistory> DisputeHistories => Set<DisputeHistory>();
    public DbSet<ReserveHoldHistory> ReserveHoldHistories => Set<ReserveHoldHistory>();
    public DbSet<CrossBorderTransferHistory> CrossBorderTransferHistories => Set<CrossBorderTransferHistory>();
    public DbSet<MerchantHistory> MerchantHistories => Set<MerchantHistory>();
    public DbSet<PayoutGateHistory> PayoutGateHistories => Set<PayoutGateHistory>();

    // 營運：排程心跳。
    public DbSet<JobHeartbeat> JobHeartbeats => Set<JobHeartbeat>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 歷史列的共同欄位在 C# 基底類別上，但基底不是 EF 實體（不要 TPH／TPC），欄位直接落在五張各自的表。
        modelBuilder.Ignore<StatusHistory>();
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaymentSystemDbContext).Assembly);
    }

    // ── 稽核：狀態變更與歷史列同一個資料庫交易（design/08-audit-trail.md）──
    //
    // 為什麼不是直接在存檔前把歷史列一起 Add：新實體的 Id 是 IDENTITY，存檔前還是 0，歷史列拿不到。
    // 所以分兩步——先存實體、再用拿到的 Id 存歷史列——兩步包在同一個交易裡，要嘛一起進去、要嘛一起不進去。
    // 這樣 CapturePaymentHandler 的並發重試迴圈（第一次存檔撞 RowVersion 衝突）不會留下歷史，
    // 不像用 Log 記會留下「記了三次、實際只發生一次」。
    // 掛在 DbContext 而不是 EfUnitOfWork：EfIdempotencyStore 也直接呼叫同步 SaveChanges，
    // 若只攔 UoW，同一個 context 裡待存的付款變更可能被那一次存檔順帶提交而漏記歷史。

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardHistoryAppendOnly();
        List<Func<StatusHistory>> pending = StatusHistoryRecorder.Collect(ChangeTracker, actorContext, DateTimeOffset.UtcNow);
        if (pending.Count == 0)
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        using var transaction = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
        int affected = base.SaveChanges(acceptAllChangesOnSuccess);
        AddHistories(pending);
        affected += base.SaveChanges(acceptAllChangesOnSuccess);
        transaction?.Commit();
        return affected;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardHistoryAppendOnly();
        List<Func<StatusHistory>> pending = StatusHistoryRecorder.Collect(ChangeTracker, actorContext, DateTimeOffset.UtcNow);
        if (pending.Count == 0)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        await using var transaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        int affected = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        AddHistories(pending);
        affected += await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return affected;
    }

    private void AddHistories(List<Func<StatusHistory>> pending)
    {
        foreach (Func<StatusHistory> create in pending)
        {
            Add(create());
        }
    }

    /// <summary>歷史列只准 INSERT：任何修改或刪除的企圖當場丟例外（資料庫權限層的限制是另一道，這裡是應用層）。</summary>
    private void GuardHistoryAppendOnly()
    {
        if (ChangeTracker.Entries<StatusHistory>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("狀態變更歷史只准新增，不可修改或刪除（design/08-audit-trail.md）");
        }
    }
}
