using PaymentSystem.Api.Features.Commands.CreatePayoutRequest;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using PaymentSystem.Api.Features.Commands.AuthorizePayment;
using PaymentSystem.Api.Features.Commands.CapturePayment;
using PaymentSystem.Api.Features.Commands.CreateRefund;
using PaymentSystem.Api.Features.Commands.CompleteRefund;
using PaymentSystem.Api.Features.Commands.ProcessPspWebhook;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Refunds;
using PaymentSystem.Infrastructure.Persistence;
using PaymentSystem.Infrastructure.Persistence.Repositories;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Infrastructure;

public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYMENT_TEST_SQL")))
            Skip = "PAYMENT_TEST_SQL not configured; isolated SQL Server required";
    }
}

public class ScopedIdempotencySqlTests : IAsyncLifetime
{
    private readonly string _connection = new SqlConnectionStringBuilder(
        Environment.GetEnvironmentVariable("PAYMENT_TEST_SQL") ?? "")
        { InitialCatalog = "PaymentReview_" + Guid.NewGuid().ToString("N") }.ConnectionString;

    private PaymentSystemDbContext Open()
    {
        var actor = new ActorContext();
        actor.Set(Actor.Job("integration-test"));
        return new PaymentSystemDbContext(new DbContextOptionsBuilder<PaymentSystemDbContext>()
            .UseSqlServer(_connection).Options, actor);
    }

    public async Task InitializeAsync()
    {
        await using var db = Open();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = Open();
        await db.Database.EnsureDeletedAsync(); // only the GUID-named DB above
    }

    [SqlServerFact]
    public async Task ScopedPkAndNonTargetDbErrors()
    {
        var now = DateTimeOffset.UtcNow;
        var scope = new IdempotencyScope(1, "Capture", "shared");
        using var a = Open();
        using var b = Open();
        var first = new EfIdempotencyStore(a);
        var second = new EfIdempotencyStore(b);
        Assert.True(first.TryStart(IdempotencyRecord.Start(scope, "hash", now)));
        Assert.False(second.TryStart(IdempotencyRecord.Start(scope, "hash", now)));
        Assert.False(b.ChangeTracker.HasChanges());
        Assert.True(second.TryStart(IdempotencyRecord.Start(new IdempotencyScope(2, "Capture", "shared"), "hash", now)));
        Assert.True(second.TryStart(IdempotencyRecord.Start(new IdempotencyScope(1, "Refund", "shared"), "hash", now)));

        // 非目標唯一索引錯誤，不得偽裝成競爭。
        await a.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IX_Test_RequestHash ON dbo.IdempotencyRecords(RequestHash) WHERE RequestHash = N'other'");
        Assert.True(first.TryStart(IdempotencyRecord.Start(new IdempotencyScope(1, "Capture", "other-a"), "other", now)));
        Assert.Throws<DbUpdateException>(() => second.TryStart(IdempotencyRecord.Start(new IdempotencyScope(1, "Capture", "other-b"), "other", now)));
    }

    [SqlServerFact]
    public async Task ExpiredScope_TwoSnapshots_OnlyOneMayRestart()
    {
        var now = DateTimeOffset.UtcNow;
        var scope = new IdempotencyScope(1, "Capture", "expired");
        using (var seed = Open())
            Assert.True(new EfIdempotencyStore(seed).TryStart(IdempotencyRecord.Start(scope, "hash", now.AddDays(-2))));
        using var a = Open();
        using var b = Open();
        var sa = new EfIdempotencyStore(a);
        var sb = new EfIdempotencyStore(b);
        var ra = sa.Get(scope)!;
        var rb = sb.Get(scope)!;
        Assert.True(ra.IsExpired(now) && rb.IsExpired(now));
        // Both contexts loaded the same RowVersion before either UPDATE.
        Assert.True(sa.TryRestart(ra, "winner", now));
        Assert.False(sb.TryRestart(rb, "loser", now));
        Assert.False(b.ChangeTracker.HasChanges());
    }

    [SqlServerFact]
    public async Task Upgrade_QuarantinesLegacyKeyWithoutReplay()
    {
        await using var db = Open();
        // 全新 GUID 測試庫，從上一版向上升級，不靠破壞式 Down。
        await db.Database.EnsureDeletedAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261103025505_AddReturnFeeAccounting");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO dbo.IdempotencyRecords ([Key], CreatedAt, ExpiresAt, RequestHash, Status, ResponseBody)
            VALUES (N'legacy', SYSDATETIMEOFFSET(), DATEADD(day, 1, SYSDATETIMEOFFSET()), N'hash', N'Completed', {0})
            """, "{}");
        await migrator.MigrateAsync();
        var store = new EfIdempotencyStore(db);
        Assert.True(store.HasLegacyKey("legacy"));
        Assert.Empty(await db.IdempotencyRecords.ToListAsync());
        await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync("20261103025505_AddReturnFeeAccounting"));
        Assert.Throws<RequestInProgressException>(() => new IdempotencyGuard(store, new FixedClock(DateTimeOffset.UtcNow))
            .CheckOrStart<object>(new IdempotencyScope(1, "Capture", "legacy"), new { Amount = 1 }));
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.LegacyIdempotencyRecords SET ReviewedAt = SYSDATETIMEOFFSET() WHERE [Key] = N'legacy'");
        Assert.False(store.HasLegacyKey("legacy"));
    }

    [SqlServerFact]
    public async Task AuthorizeFailedCommit_RetryUsesSpoolAndCreatesOnePayment()
    {
        Guid merchantId;
        await using (var db = Open())
        {
            var merchant = new Merchant("Synthetic authorization merchant");
            db.Merchants.Add(merchant);
            await db.SaveChangesAsync();
            merchantId = merchant.PublicId;
        }
        var client = new FakeAuthorizationClient();
        var spool = new InMemoryPspResultSpool();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var command = new AuthorizePaymentCommand(merchantId, 10000, "TWD", 0, "auth");
        AuthorizePaymentHandler Build(PaymentSystemDbContext db, IUnitOfWork uow) =>
            new(new EfPaymentRepository(db), new EfMerchantRepository(db), client, spool,
                new IdempotencyGuard(new EfIdempotencyStore(db), clock), uow, NullLogger<AuthorizePaymentHandler>.Instance);
        await using (var db = Open())
            await Assert.ThrowsAsync<PaymentResultUnknownException>(() => Build(db, new ThrowingUnitOfWork()).Handle(command, default));
        Assert.Equal(1, client.CallCount);
        Assert.Equal(1, spool.Count);
        await using (var db = Open())
        {
            Assert.Empty(await db.Payments.ToListAsync());
            Assert.Equal(IdempotencyStatus.OutcomeUnknown, (await db.IdempotencyRecords.SingleAsync()).Status);
            clock.Advance(TimeSpan.FromDays(2));
            var cleanup = new EfIdempotencyStore(db);
            Assert.Equal(0, cleanup.RemoveStaleInProgress(clock.UtcNow.AddMinutes(-10)));
            Assert.Equal(0, cleanup.RemoveExpired(clock.UtcNow));
        }
        await using (var db = Open())
        {
            var handler = Build(db, new EfUnitOfWork(db));
            var result = await handler.Handle(command, default);
            Assert.True(result.Success);
            Assert.Equal(result, await handler.Handle(command, default));
        }
        Assert.Equal(1, client.CallCount);
        Assert.Equal(0, spool.Count);
        await using var check = Open();
        Assert.Single(await check.Payments.ToListAsync());
        Assert.Equal(IdempotencyStatus.Completed, (await check.IdempotencyRecords.SingleAsync()).Status);
    }

    private async Task<(Guid PublicId, long MerchantId)> SeedPayment()
    {
        await using var db = Open();
        var merchant = new Merchant("Synthetic merchant");
        db.Merchants.Add(merchant);
        await db.SaveChangesAsync();
        var payment = new Payment(merchant.Id, new Money(10000, "TWD"), new Money(0, "TWD"), "psp_" + Guid.NewGuid().ToString("N"));
        payment.TryTransitionTo(PaymentStatus.Authorized);
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return (payment.PublicId, merchant.Id);
    }

    private static CapturePaymentHandler Capture(PaymentSystemDbContext db, IUnitOfWork uow) =>
        new(new EfPaymentRepository(db), new EfLedgerRepository(db), new EfOutboxRepository(db),
            new IdempotencyGuard(new EfIdempotencyStore(db), new FixedClock(DateTimeOffset.UtcNow)), uow);

    [SqlServerFact]
    public async Task ConcurrentCaptureDifferentKeys_CommitsOneLedgerAndOutbox()
    {
        var payment = await SeedPayment();
        await using var a = Open();
        await using var b = Open();
        var point = new Rendezvous();
        var one = Capture(a, new SynchronizedSave(a, point)).Handle(new CapturePaymentCommand(payment.PublicId, "a"), default);
        var two = Capture(b, new SynchronizedSave(b, point)).Handle(new CapturePaymentCommand(payment.PublicId, "b"), default);
        await Task.WhenAll(one, two);
        Assert.False(a.ChangeTracker.HasChanges());
        Assert.False(b.ChangeTracker.HasChanges());
        await using var check = Open();
        Assert.Equal(PaymentStatus.Captured, (await check.Payments.SingleAsync()).Status);
        Assert.Equal(1, await check.LedgerTransactions.CountAsync());
        Assert.Equal(1, await check.OutboxMessages.CountAsync());
        Assert.Equal(2, await check.IdempotencyRecords.CountAsync(r => r.Status == IdempotencyStatus.Completed));
        var entries = await check.LedgerEntries.ToListAsync();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, row => Assert.Equal("TWD", row.Currency));
        Assert.Contains(entries, row => row.AccountId == "merchant-payable" && row.AmountMinorUnit == 10000 &&
            row.Direction == PaymentSystem.Domain.Ledger.LedgerDirection.Credit);
        Assert.Equal(10250L, entries.Where(row => row.Direction == PaymentSystem.Domain.Ledger.LedgerDirection.Debit).Sum(row => row.AmountMinorUnit));
        Assert.Equal(10250L, entries.Where(row => row.Direction == PaymentSystem.Domain.Ledger.LedgerDirection.Credit).Sum(row => row.AmountMinorUnit));
    }

    [SqlServerFact]
    public async Task FinalCommitFailure_RollsBackPaymentLedgerOutboxAndCompletion()
    {
        var payment = await SeedPayment();
        await using (var setup = Open())
            await setup.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.OutboxMessages ADD CONSTRAINT CK_Test_Fail CHECK (EventType <> N'payment.captured')");
        await using (var db = Open())
            await Assert.ThrowsAsync<DbUpdateException>(() => Capture(db, new EfUnitOfWork(db))
                .Handle(new CapturePaymentCommand(payment.PublicId, "fail"), default));
        await using var check = Open();
        Assert.Equal(PaymentStatus.Authorized, (await check.Payments.SingleAsync()).Status);
        Assert.Empty(await check.LedgerTransactions.ToListAsync());
        Assert.Empty(await check.LedgerEntries.ToListAsync());
        Assert.Empty(await check.OutboxMessages.ToListAsync());
        var record = await check.IdempotencyRecords.SingleAsync();
        Assert.Equal(IdempotencyStatus.InProgress, record.Status);
        Assert.Null(record.ResponseBody);
    }

    [SqlServerFact]
    public async Task ConcurrentRefundReservations_DoNotExceedPayment()
    {
        var payment = await SeedPayment();
        await using (var db = Open())
            Assert.True((await Capture(db, new EfUnitOfWork(db)).Handle(new CapturePaymentCommand(payment.PublicId, "capture"), default)).Success);
        await using var a = Open();
        await using var b = Open();
        var point = new Rendezvous();
        CreateRefundHandler Build(PaymentSystemDbContext db) => new(new EfPaymentRepository(db), new EfRefundRepository(db),
            new IdempotencyGuard(new EfIdempotencyStore(db), new FixedClock(DateTimeOffset.UtcNow)), new SynchronizedSave(db, point));
        var results = await Task.WhenAll(
            Build(a).Handle(new CreateRefundCommand(payment.PublicId, 6000, "TWD", "refund-a"), default),
            Build(b).Handle(new CreateRefundCommand(payment.PublicId, 6000, "TWD", "refund-b"), default));
        var winner = Assert.Single(results, r => r.Success);
        await using (var db = Open())
        {
            var complete = new CompleteRefundHandler(new EfPaymentRepository(db), new EfRefundRepository(db), new EfLedgerRepository(db), new EfUnitOfWork(db));
            Assert.True((await complete.Handle(new CompleteRefundCommand(winner.RefundId!.Value, true), default)).Success);
            Assert.True((await complete.Handle(new CompleteRefundCommand(winner.RefundId!.Value, true), default)).Success);
        }
        await using var check = Open();
        Assert.Equal(6000, (await check.Payments.SingleAsync()).AmountRefundedMinorUnit);
        Assert.Equal(RefundStatus.Succeeded, (await check.Refunds.SingleAsync()).Status);
        Assert.Equal(1, await check.LedgerTransactions.CountAsync(t => t.SourceType == "Refund"));
    }

    private async Task<ProcessPspWebhookResult> DeliverAml(Guid paymentId, string eventId, bool frozen,
        Func<PaymentSystemDbContext, IUnitOfWork>? build = null)
    {
        var actor = new ActorContext();
        await using var db = new PaymentSystemDbContext(new DbContextOptionsBuilder<PaymentSystemDbContext>()
            .UseSqlServer(_connection).Options, actor);
        var handler = new ProcessPspWebhookHandler(new EfPaymentRepository(db), new FakeWebhookSignatureVerifier(),
            new IdempotencyGuard(new EfIdempotencyStore(db), new FixedClock(DateTimeOffset.UtcNow)),
            new EfMerchantNotificationRepository(db), new EfOutboxRepository(db), actor, build?.Invoke(db) ?? new EfUnitOfWork(db));
        var evt = new PspWebhookEvent(eventId, frozen ? "payment.aml_frozen" : "payment.aml_cleared", paymentId, "review");
        return await handler.Handle(new ProcessPspWebhookCommand("raw", "sig", evt), default);
    }

    [SqlServerFact]
    public async Task AmlCompletionFailure_RollsBackHoldAndAudit()
    {
        var payment = await SeedPayment();
        await using var check = Open();
        var before = await check.PaymentHistories.CountAsync();
        await check.Database.ExecuteSqlRawAsync(
            "ALTER TABLE dbo.IdempotencyRecords ADD CONSTRAINT CK_RejectCompletion CHECK ([ResponseBody] IS NULL)");
        await Assert.ThrowsAsync<DbUpdateException>(() => DeliverAml(payment.PublicId, "freeze", true));
        Assert.False((await check.Payments.SingleAsync()).IsOnHold);
        Assert.Equal(before, await check.PaymentHistories.CountAsync());
        var record = await check.IdempotencyRecords.SingleAsync();
        Assert.Equal(IdempotencyStatus.InProgress, record.Status);
        Assert.Null(record.ResponseBody);
    }

    [SqlServerFact]
    public async Task AmlReplay_AfterClear_DoesNotRefreeze()
    {
        var payment = await SeedPayment();
        var frozen = await DeliverAml(payment.PublicId, "freeze", true);
        Assert.True(frozen.Success);
        await using (var db = Open())
            Assert.True((await db.Payments.SingleAsync()).IsOnHold);
        Assert.True((await DeliverAml(payment.PublicId, "clear", false)).Success);
        Assert.Equal(frozen, await DeliverAml(payment.PublicId, "freeze", true));
        await using var check = Open();
        Assert.False((await check.Payments.SingleAsync()).IsOnHold);
        Assert.Equal(2, await check.IdempotencyRecords.CountAsync(r => r.Status == IdempotencyStatus.Completed));
    }

    [SqlServerFact]
    public async Task AmlClear_ReloadAfterExpiry_NotifiesOnce()
    {
        var payment = await SeedPayment();
        Assert.True((await DeliverAml(payment.PublicId, "freeze", true)).Success);
        int attempts = 0;
        var result = await DeliverAml(payment.PublicId, "clear", false, db => new BeforeAmlCommit(db, async () =>
        {
            if (++attempts != 1) return;
            await using var other = Open();
            Assert.True((await other.Payments.SingleAsync()).TryExpire());
            await other.SaveChangesAsync();
        }));
        Assert.True(result.Success);
        Assert.Equal(2, attempts);
        Assert.Equal(result, await DeliverAml(payment.PublicId, "clear", false));
        await using var check = Open();
        Assert.Equal(PaymentStatus.Voided, (await check.Payments.SingleAsync()).Status);
        Assert.Single(await check.MerchantNotifications.ToListAsync());
        Assert.Equal("payment.reauthorization_required", (await check.OutboxMessages.SingleAsync()).EventType);
    }

    [SqlServerFact]
    public async Task AmlRepeatedConflict_DoesNotCache409()
    {
        var payment = await SeedPayment();
        int attempts = 0;
        var result = await DeliverAml(payment.PublicId, "freeze", true, db => new BeforeAmlCommit(db, async () =>
        {
            await using var other = Open();
            Assert.True((await other.Payments.SingleAsync()).SetOnHold(false, $"competing-{++attempts}"));
            await other.SaveChangesAsync();
        }));
        Assert.Equal(409, result.StatusCode);
        Assert.Equal(3, attempts);
        await using var check = Open();
        Assert.False((await check.Payments.SingleAsync()).IsOnHold);
        var record = await check.IdempotencyRecords.SingleAsync();
        Assert.Equal(IdempotencyStatus.InProgress, record.Status);
        Assert.Null(record.ResponseBody);
    }

    private sealed class BeforeAmlCommit(PaymentSystemDbContext db, Func<Task> before) : IUnitOfWork
    {
        public async Task SaveChangesAsync()
        {
            await before();
            await db.SaveChangesAsync();
        }
    }

    [SqlServerFact]
    public async Task FirstPayoutRace_OnlyOneReservationCanSpendBalance()
    {
        var payment = await SeedPayment();
        Guid merchant;
        await using (var db = Open())
        {
            merchant = (await db.Merchants.SingleAsync()).PublicId;
            Assert.True((await Capture(db, new EfUnitOfWork(db))
                .Handle(new CapturePaymentCommand(payment.PublicId, "cap"), default)).Success);
        }
        var point = new Rendezvous();
        async Task<bool> Reserve(string key)
        {
            await using var db = Open();
            var handler = new CreatePayoutRequestHandler(new EfMerchantRepository(db), new EfPayoutReservationRepository(db),
                new EfPayoutRequestRepository(db), new EfLedgerRepository(db),
                new IdempotencyGuard(new EfIdempotencyStore(db), new FixedClock(DateTimeOffset.UtcNow)),
                new InMemoryPayoutGate(), new SynchronizedSave(db, point));
            return (await handler.Handle(new CreatePayoutRequestCommand(merchant, 6000, "TWD", key), default)).Success;
        }
        var results = await Task.WhenAll(Reserve("a"), Reserve("b"));
        Assert.Single(results, x => x);
        await using var check = Open();
        Assert.Equal(6000L, (await check.PayoutReservations.SingleAsync()).ReservedAmountMinorUnit);
        Assert.Single(await check.PayoutRequests.ToListAsync());
    }

    [SqlServerFact]
    public async Task ConcurrentFirstReservation_HasOneWinner()
    {
        var rendezvous = new Rendezvous();
        var scope = new IdempotencyScope(1, "Capture", "shared");
        async Task<bool> Try()
        {
            await using var db = Open();
            var store = new EfIdempotencyStore(db);
            Assert.Null(store.Get(scope));
            await rendezvous.Arrive();
            return store.TryStart(IdempotencyRecord.Start(scope, "hash", DateTimeOffset.UtcNow));
        }
        Assert.Single(await Task.WhenAll(Try(), Try()), won => won);
    }

    private sealed class Rendezvous
    {
        private int _arrived;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Arrive()
        {
            if (Interlocked.Increment(ref _arrived) == 2) _release.TrySetResult();
            return _release.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    private sealed class SynchronizedSave(PaymentSystemDbContext db, Rendezvous point) : IUnitOfWork
    {
        private bool _first = true;
        public async Task SaveChangesAsync()
        {
            if (_first) { _first = false; await point.Arrive(); }
            await db.SaveChangesAsync();
        }
    }
}
