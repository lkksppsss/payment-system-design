using PaymentSystem.Api.Features.Commands.AuthorizePayment;
using Microsoft.Extensions.Logging.Abstractions;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class AuthorizePaymentHandlerTests
{
    private readonly InMemoryMerchantRepository _merchants = new();
    private readonly Merchant _merchant;

    public AuthorizePaymentHandlerTests()
    {
        _merchant = _merchants.Add("測試商家"); // 商家已存在於資料庫（有 bigint Id 與 PublicId）
    }

    private AuthorizePaymentHandler CreateHandler(
        InMemoryPaymentRepository paymentRepo, IAuthorizationClient authClient, InMemoryIdempotencyStore? idemStore = null,
        InMemoryPspResultSpool? spool = null, IUnitOfWork? unitOfWork = null) =>
        new(paymentRepo, _merchants, authClient, spool ?? new InMemoryPspResultSpool(),
            new IdempotencyGuard(idemStore ?? new InMemoryIdempotencyStore(), new FixedClock(DateTimeOffset.UtcNow)),
            unitOfWork ?? new NoOpUnitOfWork(), NullLogger<AuthorizePaymentHandler>.Instance);

    [Theory]
    [InlineData(PaymentStatus.Created, true)]
    [InlineData(PaymentStatus.Failed, true)]
    [InlineData(PaymentStatus.Captured, false)]
    public async Task ConflictingSpool_NeverCompletesOrResends(PaymentStatus state, bool approved)
    {
        var payments = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(state, new Money(1000, "TWD"), new Money(30, "TWD"),
            "psp_conflict", merchantId: _merchant.Id);
        payments.Save(payment);
        var client = new FakeAuthorizationClient();
        var store = new InMemoryIdempotencyStore();
        var spool = new InMemoryPspResultSpool();
        spool.Append(new PspResultSpoolEntry("conflict", _merchant.PublicId, 1000, "TWD", 30,
            "psp_conflict", approved, null, DateTimeOffset.UtcNow, IdempotencyOperations.Authorize));

        await Assert.ThrowsAsync<PaymentResultUnknownException>(() => CreateHandler(payments, client, store, spool)
            .Handle(Command(_merchant.PublicId, "conflict"), default));

        Assert.Equal(0, client.CallCount);
        Assert.Equal(1, spool.Count);
        Assert.Equal(state, payment.Status);
        Assert.Equal(IdempotencyStatus.OutcomeUnknown, store.Get(
            new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "conflict"))!.Status);
    }

    [Fact]
    public async Task StaleSuccessfulReplay_CreatedPaymentRequiresReconciliation()
    {
        var payments = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Created, new Money(1000, "TWD"),
            new Money(30, "TWD"), merchantId: _merchant.Id);
        payments.Save(payment);
        var client = new FakeAuthorizationClient();
        var store = new InMemoryIdempotencyStore();
        var guard = new IdempotencyGuard(store, new FixedClock(DateTimeOffset.UtcNow));
        var command = Command(_merchant.PublicId, "old");
        var scope = new IdempotencyScope(_merchant.Id, IdempotencyOperations.Authorize, "old");
        Assert.Null(guard.CheckOrStart<AuthorizePaymentResult>(scope, command));
        guard.Complete(scope, new AuthorizePaymentResult(true, payment.PublicId, null));

        await Assert.ThrowsAsync<PaymentResultUnknownException>(() =>
            CreateHandler(payments, client, store).Handle(command, default));
        Assert.Equal(0, client.CallCount);
        Assert.Equal(PaymentStatus.Created, payment.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("TW")]
    [InlineData("TWDD")]
    [InlineData("TWD ")]
    [InlineData("twd")]
    [InlineData("TW1")]
    [InlineData("ＴＷＤ")]
    [InlineData("ZZZ")]
    public async Task InvalidCurrency_DoesNotReserveOrCallPsp(string? currency)
    {
        var payments = new InMemoryPaymentRepository();
        var client = new FakeAuthorizationClient();
        var spool = new InMemoryPspResultSpool();
        var handler = CreateHandler(payments, client, spool: spool);
        var command = new AuthorizePaymentCommand(_merchant.PublicId, 1000, currency!, 0, "currency");

        var rejected = await handler.Handle(command, default);

        Assert.False(rejected.Success);
        Assert.Null(rejected.PaymentId);
        Assert.Equal(0, client.CallCount);
        Assert.Equal(0, spool.Count);
        Assert.Null(payments.GetByPspTransactionId(client.PspTransactionId));

        var corrected = command with { Currency = "TWD" };
        var approved = await handler.Handle(corrected, default);
        Assert.True(approved.Success);
        Assert.Equal(approved, await handler.Handle(corrected, default));
        Assert.Equal(1, client.CallCount);
    }

    [Theory]
    [InlineData("TWD")]
    [InlineData("USD")]
    [InlineData("JPY")]
    public async Task SupportedCurrency_PersistsUnchanged(string currency)
    {
        var payments = new InMemoryPaymentRepository();
        var client = new FakeAuthorizationClient();
        var result = await CreateHandler(payments, client).Handle(
            new AuthorizePaymentCommand(_merchant.PublicId, 1000, currency, 0, "supported"), default);

        Assert.True(result.Success);
        Assert.Equal(1, client.CallCount);
        Assert.Equal(currency, payments.GetByPublicId(result.PaymentId!.Value)!.Currency);
    }

    [Fact]
    public async Task 核准後建立Authorized付款()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var authClient = new FakeAuthorizationClient { Approved = true, PspTransactionId = "psp_auth_1" };

        var result = await CreateHandler(paymentRepo, authClient)
            .Handle(new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "idem-1"), CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.PaymentId);
        var payment = paymentRepo.GetByPublicId(result.PaymentId!.Value);
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Authorized, payment!.Status);
        Assert.Equal("psp_auth_1", payment.PspTransactionId);
        Assert.Equal(_merchant.Id, payment.MerchantId); // 請求帶 PublicId，內部存的是解析後的 bigint Id
        Assert.Equal(result.PaymentId, payment.PublicId); // 回應只給 PublicId
    }

    [Fact]
    public async Task 拒絕後建立Failed付款()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var authClient = new FakeAuthorizationClient { Approved = false, PspTransactionId = "psp_auth_declined", DeclineReason = "insufficient_funds" };

        var result = await CreateHandler(paymentRepo, authClient)
            .Handle(new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "idem-2"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("insufficient_funds", result.ErrorMessage);
        var payment = paymentRepo.GetByPublicId(result.PaymentId!.Value);
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Failed, payment!.Status);
    }

    [Fact]
    public async Task 同key重送直接回放原結果不重新呼叫PSP()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var authClient = new FakeAuthorizationClient { Approved = true, PspTransactionId = "psp_auth_3" };
        var idemStore = new InMemoryIdempotencyStore();
        var handler = CreateHandler(paymentRepo, authClient, idemStore);

        var first = await handler.Handle(new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "idem-3"), CancellationToken.None);
        var second = await handler.Handle(new AuthorizePaymentCommand(_merchant.PublicId, 1000, "TWD", 30, "idem-3"), CancellationToken.None);

        Assert.Equal(first.PaymentId, second.PaymentId);
        Assert.Equal(1, authClient.CallCount); // 第二次直接回放，沒有再打一次PSP
    }

    [Fact]
    public async Task 商家PublicId不存在時回錯誤且不建立付款()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var authClient = new FakeAuthorizationClient { Approved = true };

        var result = await CreateHandler(paymentRepo, authClient)
            .Handle(new AuthorizePaymentCommand(Guid.NewGuid(), 1000, "TWD", 30, "idem-unknown-merchant"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.PaymentId);
        Assert.Equal("Merchant not found", result.ErrorMessage);
        Assert.Equal(0, authClient.CallCount); // 邊界先擋，不打 PSP
    }

    // ── write-ahead：PSP 結果先落地，再寫資料庫（design/08-launch-fear-list.md §3 第 1 發）──

    private static AuthorizePaymentCommand Command(Guid merchantId, string key, long amount = 1000) =>
        new(merchantId, amount, "TWD", 30, key);

    [Fact]
    public async Task 成功寫入資料庫後暫存區是清空的()
    {
        var spool = new InMemoryPspResultSpool();

        var result = await CreateHandler(new InMemoryPaymentRepository(), new FakeAuthorizationClient(), spool: spool)
            .Handle(Command(_merchant.PublicId, "wa-1"), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(0, spool.Count);
    }

    [Fact]
    public async Task 資料庫寫入失敗時結果已在暫存區_回結果確認中_不是泛用錯誤()
    {
        var spool = new InMemoryPspResultSpool();
        var authClient = new FakeAuthorizationClient { PspTransactionId = "psp_auth_wa2" };

        var ex = await Assert.ThrowsAsync<PaymentResultUnknownException>(() =>
            CreateHandler(new InMemoryPaymentRepository(), authClient, spool: spool, unitOfWork: new ThrowingUnitOfWork())
                .Handle(Command(_merchant.PublicId, "wa-2"), CancellationToken.None));

        Assert.Equal("wa-2", ex.Key);
        var entry = spool.Find(_merchant.PublicId, "Authorize", "wa-2");
        Assert.NotNull(entry);
        Assert.Equal("psp_auth_wa2", entry!.PspTransactionId); // PSP 已扣款成功的事實沒有只存在記憶體
        Assert.True(entry.Approved);
    }

    [Fact]
    public async Task 暫存區先於資料庫寫入_PSP回應後馬上落地()
    {
        var spool = new InMemoryPspResultSpool();
        var spoolCountWhenSaving = -1;
        var unitOfWork = new CallbackUnitOfWork(() => spoolCountWhenSaving = spool.Count);

        await CreateHandler(new InMemoryPaymentRepository(), new FakeAuthorizationClient(), spool: spool, unitOfWork: unitOfWork)
            .Handle(Command(_merchant.PublicId, "wa-3"), CancellationToken.None);

        Assert.Equal(1, spoolCountWhenSaving); // 提交資料庫的當下，暫存區已經有這筆
    }

    [Fact]
    public async Task 同一把key重送時用暫存的PSP結果_不再打PSP()
    {
        var spool = new InMemoryPspResultSpool();
        var authClient = new FakeAuthorizationClient { PspTransactionId = "psp_auth_wa4" };
        var paymentRepo = new InMemoryPaymentRepository();

        // 第一次：資料庫掛了，結果落在暫存區。
        await Assert.ThrowsAsync<PaymentResultUnknownException>(() =>
            CreateHandler(paymentRepo, authClient, spool: spool, unitOfWork: new ThrowingUnitOfWork())
                .Handle(Command(_merchant.PublicId, "wa-4"), CancellationToken.None));
        Assert.Equal(1, authClient.CallCount);

        // 資料庫恢復後同一把 key 重送（冪等紀錄停在處理中的情況由卡住掃描清掉，這裡用全新的冪等 store 模擬已清掉）。
        var result = await CreateHandler(paymentRepo, authClient, spool: spool)
            .Handle(Command(_merchant.PublicId, "wa-4"), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, authClient.CallCount); // 沒有再打一次 PSP——再打一次可能是另一筆授權，造成重複扣款
        Assert.Equal("psp_auth_wa4", paymentRepo.GetByPublicId(result.PaymentId!.Value)!.PspTransactionId);
        Assert.Equal(0, spool.Count);
    }

    [Fact]
    public async Task 暫存的結果與重送的請求內容不同時視為key被誤用()
    {
        var spool = new InMemoryPspResultSpool();
        var authClient = new FakeAuthorizationClient();
        var paymentRepo = new InMemoryPaymentRepository();

        await Assert.ThrowsAsync<PaymentResultUnknownException>(() =>
            CreateHandler(paymentRepo, authClient, spool: spool, unitOfWork: new ThrowingUnitOfWork())
                .Handle(Command(_merchant.PublicId, "wa-5", amount: 1000), CancellationToken.None));

        await Assert.ThrowsAsync<IdempotencyKeyReusedException>(() =>
            CreateHandler(paymentRepo, authClient, spool: spool)
                .Handle(Command(_merchant.PublicId, "wa-5", amount: 9999), CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostReply_AfterCleanup_OnlyQueriesOriginalAuthorization(bool canConfirm)
    {
        var client = new LostReplyClient(canConfirm);
        var payments = new InMemoryPaymentRepository();
        var store = new InMemoryIdempotencyStore();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var handler = new AuthorizePaymentHandler(payments, _merchants, client, new InMemoryPspResultSpool(),
            new IdempotencyGuard(store, clock), new NoOpUnitOfWork(), NullLogger<AuthorizePaymentHandler>.Instance);
        var cmd = Command(_merchant.PublicId, "lost");

        await Assert.ThrowsAsync<PaymentResultUnknownException>(() => handler.Handle(cmd, default));
        clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(0, store.RemoveStaleInProgress(clock.UtcNow.AddMinutes(-10)));
        Assert.Equal(0, store.RemoveExpired(clock.UtcNow));
        await Assert.ThrowsAsync<IdempotencyKeyReusedException>(() =>
            handler.Handle(cmd with { AmountMinorUnit = 900 }, default));
        if (canConfirm)
        {
            var result = await handler.Handle(cmd, default);
            Assert.True(result.Success);
            Assert.Equal(result.PaymentId, payments.GetByPspTransactionId("psp-lost")!.PublicId);
            clock.Advance(TimeSpan.FromDays(2));
            Assert.Equal(0, store.RemoveExpired(clock.UtcNow));
            Assert.Equal(result, await handler.Handle(cmd, default));
        }
        else
        {
            await Assert.ThrowsAsync<PaymentResultUnknownException>(() => handler.Handle(cmd, default));
            Assert.Null(payments.GetByPspTransactionId("psp-lost"));
        }
        Assert.Equal(1, client.Sent);
        Assert.Equal(1, client.Queries);
    }

    [Fact]
    public async Task ConcurrentStubCalls_ReplayOneProviderTransaction()
    {
        var stub = new PaymentSystem.Infrastructure.Authorization.StubAuthorizationClient();
        var request = new AuthorizationRequest(100, "TWD", "same-provider-id");
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Task.Run(() => stub.AuthorizeAsync(request, default))));
        Assert.Single(responses.Select(x => x.PspTransactionId).Distinct());
        Assert.Equal(responses[0], await stub.QueryAsync(request, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stub.AuthorizeAsync(request with { AmountMinorUnit = 101 }, default));
    }

    private sealed class LostReplyClient(bool canConfirm) : IAuthorizationClient
    {
        public int Sent, Queries;
        private AuthorizationRequest? _sent;
        public Task<AuthorizationResult> AuthorizeAsync(AuthorizationRequest request, CancellationToken token)
        {
            Sent++;
            _sent = request;
            throw new TimeoutException();
        }

        public Task<AuthorizationResult?> QueryAsync(AuthorizationRequest request, CancellationToken token)
        {
            Queries++;
            Assert.Equal(_sent, request);
            return Task.FromResult<AuthorizationResult?>(canConfirm ? new AuthorizationResult(true, "psp-lost", null) : null);
        }
    }

    [Fact]
    public async Task PSP自己丟例外時沒有收到結果_不寫暫存()
    {
        var spool = new InMemoryPspResultSpool();

        await Assert.ThrowsAsync<PaymentResultUnknownException>(() =>
            CreateHandler(new InMemoryPaymentRepository(), new ThrowingAuthorizationClient(), spool: spool)
                .Handle(Command(_merchant.PublicId, "wa-6"), CancellationToken.None));

        Assert.Equal(0, spool.Count); // timeout ≠ 失敗，也不是成功：沒有結果可存，維持原本「不假裝」的語意
    }
}

public class CallbackUnitOfWork(Action onSave) : IUnitOfWork
{
    public Task SaveChangesAsync()
    {
        onSave();
        return Task.CompletedTask;
    }
}

public class ThrowingAuthorizationClient : IAuthorizationClient
{
    public Task<AuthorizationResult> AuthorizeAsync(AuthorizationRequest request, CancellationToken cancellationToken) =>
        throw new TimeoutException("PSP timeout");
}
