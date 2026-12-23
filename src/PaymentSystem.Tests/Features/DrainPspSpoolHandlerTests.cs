using Microsoft.Extensions.Logging.Abstractions;

using PaymentSystem.Api.Features.Commands.AuthorizePayment;
using PaymentSystem.Api.Features.Commands.DrainPspSpool;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class DrainPspSpoolHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryMerchantRepository _merchants = new();
    private readonly InMemoryPaymentRepository _payments = new();
    private readonly InMemoryPspResultSpool _spool = new();
    private readonly InMemoryIdempotencyStore _idem = new();
    private readonly Merchant _merchant;

    public DrainPspSpoolHandlerTests()
    {
        _merchant = _merchants.Add("商家A");
    }

    private DrainPspSpoolHandler CreateHandler() =>
        new(_spool, _payments, _merchants, new IdempotencyGuard(_idem, new FixedClock(Now)), new NoOpUnitOfWork(), new FixedClock(Now),
            NullLogger<DrainPspSpoolHandler>.Instance);

    private PspResultSpoolEntry Spool(string key, string pspId = "psp_1", bool approved = true, TimeSpan? age = null, Guid? merchant = null)
    {
        var entry = new PspResultSpoolEntry(key, merchant ?? _merchant.PublicId, 1000, "TWD", 30, pspId, approved, approved ? null : "declined", Now - (age ?? TimeSpan.FromMinutes(10)), IdempotencyOperations.Authorize);
        _spool.Append(entry);
        return entry;
    }

    [Theory]
    [InlineData(PaymentStatus.Created, true, false)]
    [InlineData(PaymentStatus.Created, false, false)]
    [InlineData(PaymentStatus.Authorized, true, true)]
    [InlineData(PaymentStatus.Authorized, false, false)]
    [InlineData(PaymentStatus.Captured, true, true)]
    [InlineData(PaymentStatus.Captured, false, false)]
    [InlineData(PaymentStatus.Voided, true, true)]
    [InlineData(PaymentStatus.Voided, false, false)]
    [InlineData(PaymentStatus.Failed, true, false)]
    [InlineData(PaymentStatus.Failed, false, true)]
    public async Task ExistingPayment_OnlyMatchingOutcomeMayClearSpool(PaymentStatus state, bool approved, bool matches)
    {
        var payment = PaymentBuilder.InStatus(state, new PaymentSystem.Domain.Common.Money(1000, "TWD"),
            new PaymentSystem.Domain.Common.Money(30, "TWD"), "psp_state", merchantId: _merchant.Id);
        _payments.Save(payment);
        Spool("state", "psp_state", approved);

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), default);

        Assert.Equal(state, payment.Status);
        Assert.Equal(matches ? 0 : 1, result.Stuck);
        Assert.Equal(matches ? 1 : 0, result.AlreadyRecorded);
        Assert.Equal(matches ? 0 : 1, _spool.Count);
        var scope = new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "state");
        if (!matches)
        {
            Assert.Null(_idem.Get(scope));
            return;
        }
        var replay = new IdempotencyGuard(_idem, new FixedClock(Now)).CheckOrStart<AuthorizePaymentResult>(
            scope, new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "state"));
        Assert.NotNull(replay);
        Assert.Equal(payment.PublicId, replay!.PaymentId);
        Assert.Equal(approved, replay.Success);
    }

    [Fact]
    public async Task InvalidCurrency_RetainsEvidenceAndProcessesNextEntry()
    {
        _spool.Append(new PspResultSpoolEntry("bad", _merchant.PublicId, 1000, "TWDD", 30,
            "psp_bad", true, null, Now.AddMinutes(-20), IdempotencyOperations.Authorize));
        Spool("good", "psp_good");

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), default);

        Assert.Equal(1, result.Stuck);
        Assert.Equal(1, result.Recovered);
        Assert.Equal("bad", Assert.Single(_spool.List()).IdempotencyKey);
        Assert.Null(_payments.GetByPspTransactionId("psp_bad"));
        Assert.Null(_idem.Get(new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "bad")));
        Assert.NotNull(_payments.GetByPspTransactionId("psp_good"));
    }

    [Fact]
    public async Task 資料庫恢復後把暫存的授權補寫成Payment_並補好冪等紀錄()
    {
        Spool("k1", "psp_k1");

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(1, result.Recovered);
        var payment = _payments.GetByPspTransactionId("psp_k1");
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Authorized, payment!.Status);
        Assert.Equal(_merchant.Id, payment.MerchantId);
        Assert.Equal(0, _spool.Count);

        // 關鍵：冪等紀錄也補好了，商家之後用同一把 key 重送會重播同一個結果，不會再打一次 PSP。
        IdempotencyRecord? record = _idem.Get(new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "k1"));
        Assert.NotNull(record);
        Assert.Equal(IdempotencyStatus.Completed, record!.Status);
        var replay = new IdempotencyGuard(_idem, new FixedClock(Now))
            .CheckOrStart<AuthorizePaymentResult>(new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "k1"), new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "k1"));
        Assert.NotNull(replay);
        Assert.Equal(payment.PublicId, replay!.PaymentId);
    }

    [Fact]
    public async Task PSP拒絕的結果補寫成Failed付款()
    {
        Spool("k2", "psp_k2", approved: false);

        await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(PaymentStatus.Failed, _payments.GetByPspTransactionId("psp_k2")!.Status);
    }

    [Fact]
    public async Task 太新的暫存不碰_原請求可能還在跑()
    {
        Spool("k3", age: TimeSpan.FromSeconds(30));

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Recovered);
        Assert.Equal(1, _spool.Count);
    }

    [Fact]
    public async Task 資料庫其實已經有這筆_只清暫存_不重複建立()
    {
        var existing = new Payment(_merchant.Id, new PaymentSystem.Domain.Common.Money(1000, "TWD"), new PaymentSystem.Domain.Common.Money(30, "TWD"), "psp_k4");
        Assert.True(existing.TryTransitionTo(PaymentStatus.Authorized));
        _payments.Save(existing);
        Spool("k4", "psp_k4");

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(1, result.AlreadyRecorded);
        Assert.Equal(0, result.Recovered);
        Assert.Equal(0, _spool.Count);
    }

    [Fact]
    public async Task 未決授權取得一致的暫存證據即可補寫()
    {
        Spool("k5", "psp_k5");
        // 模擬原請求已經走到「處理中」就死了：用同一份請求內容登記，hash 才會跟補寫程序重建的命令一致。
        new IdempotencyGuard(_idem, new FixedClock(Now.AddMinutes(-1)))
            .CheckOrStart<AuthorizePaymentResult>(new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "k5"), new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "k5"));

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(1, result.Recovered);
        Assert.NotNull(_payments.GetByPspTransactionId("psp_k5"));
        Assert.Equal(0, _spool.Count);
    }

    [Fact]
    public async Task 商家不存在時不猜_記為需人工處理並保留暫存()
    {
        Spool("k6", "psp_k6", merchant: Guid.NewGuid());

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(1, result.Stuck);
        Assert.Equal(1, _spool.Count);
    }

    [Fact]
    public async Task 回報暫存區深度與最老存活時間()
    {
        Spool("a", "psp_a", age: TimeSpan.FromMinutes(30));
        Spool("b", "psp_b", age: TimeSpan.FromMinutes(5));

        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(2, result.Total);
        Assert.Equal(30 * 60, result.OldestAgeSeconds);
    }

    [Fact]
    public async Task 暫存區是空的就什麼都不做()
    {
        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), CancellationToken.None);

        Assert.Equal(new DrainPspSpoolResult(0, 0, 0, 0, 0, 0), result);
    }

    [Fact]
    public async Task SameKeyAcrossMerchants_RecoversBothIndependently()
    {
        var other = _merchants.Add("Other");
        Spool("shared", "psp_a");
        Spool("shared", "psp_b", merchant: other.PublicId);
        Assert.Equal(2, _spool.Count);
        var result = await CreateHandler().Handle(new DrainPspSpoolCommand(), default);
        Assert.Equal(2, result.Recovered);
        Assert.Equal(_merchant.Id, _payments.GetByPspTransactionId("psp_a")!.MerchantId);
        Assert.Equal(other.Id, _payments.GetByPspTransactionId("psp_b")!.MerchantId);
        Assert.Equal(0, _spool.Count);
        Assert.Equal(IdempotencyStatus.Completed, _idem.Get(new IdempotencyScope(other.Id, IdempotencyOperations.Authorize, "shared"))!.Status);
    }
}
