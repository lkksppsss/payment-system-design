using PaymentSystem.Api.Features.Commands.CreatePayoutRequest;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class CreatePayoutRequestHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryMerchantRepository _merchants = new();
    private readonly Merchant _merchant;

    public CreatePayoutRequestHandlerTests()
    {
        _merchant = _merchants.Add("商家A");
    }

    private CreatePayoutRequestHandler CreateHandler(
        InMemoryPayoutReservationRepository reservationRepo,
        InMemoryPayoutRequestRepository payoutRequestRepo,
        InMemoryLedgerRepository ledgerRepo,
        InMemoryIdempotencyStore? idemStore = null,
        InMemoryPayoutGate? gate = null) =>
        new(_merchants, reservationRepo, payoutRequestRepo, ledgerRepo,
            new IdempotencyGuard(idemStore ?? new InMemoryIdempotencyStore(), new FixedClock(Now)), gate ?? new InMemoryPayoutGate(), new NoOpUnitOfWork());

    /// <summary>模擬既有 Capture 記過的分錄，讓 merchant-payable 有 10000 可撥。</summary>
    private void SeedMerchantPayable(InMemoryLedgerRepository ledgerRepo, long amount)
    {
        ledgerRepo.Add(LedgerTransaction.Create("Payment", 1, new List<LedgerEntry> {
            LedgerEntry.Debit("psp-clearing-account", new Money(amount, "TWD")),
            LedgerEntry.Credit("merchant-payable", new Money(amount, "TWD"), merchantId: _merchant.Id),
        }));
    }

    [Fact]
    public async Task 可用餘額足夠時建立Pending並佔用額度()
    {
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var ledgerRepo = new InMemoryLedgerRepository();
        SeedMerchantPayable(ledgerRepo, 10000);

        var result = await CreateHandler(reservationRepo, payoutRequestRepo, ledgerRepo)
            .Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 6000, "TWD", "idem-1"), CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.PayoutRequestId);
        var payoutRequest = payoutRequestRepo.GetByPublicId(result.PayoutRequestId!.Value);
        Assert.NotNull(payoutRequest);
        Assert.Equal(6000, payoutRequest!.AmountMinorUnit);

        var reservation = await reservationRepo.GetOrCreateAsync(_merchant.Id, "TWD");
        Assert.Equal(6000, reservation.Reserved.MinorUnit);
    }

    [Fact]
    public async Task 超過可用餘額時拒絕且不佔用()
    {
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var ledgerRepo = new InMemoryLedgerRepository();
        SeedMerchantPayable(ledgerRepo, 10000);

        var result = await CreateHandler(reservationRepo, payoutRequestRepo, ledgerRepo)
            .Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 15000, "TWD", "idem-2"), CancellationToken.None);

        Assert.False(result.Success);
        var reservation = await reservationRepo.GetOrCreateAsync(_merchant.Id, "TWD");
        Assert.Equal(0, reservation.Reserved.MinorUnit);
    }

    [Fact]
    public async Task 兩筆請款加總超過可用餘額第二筆被拒絕()
    {
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var ledgerRepo = new InMemoryLedgerRepository();
        SeedMerchantPayable(ledgerRepo, 10000);
        var handler = CreateHandler(reservationRepo, payoutRequestRepo, ledgerRepo);

        var first = await handler.Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 7000, "TWD", "idem-3"), CancellationToken.None);
        var second = await handler.Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 7000, "TWD", "idem-4"), CancellationToken.None);

        Assert.True(first.Success);
        Assert.False(second.Success); // 7000+7000=14000 > 可用餘額10000（都還是Pending，佔用中）
    }

    /// <summary>
    /// 迴歸測試：修正前 PayoutReservation 是全系統唯一一列，商家A的請款會錯誤
    /// 佔用商家B的額度（或反過來讓商家B用商家A的餘額撥款）。現在複合鍵 (MerchantId, Currency)
    /// 讓兩個商家的可用餘額與佔用額互不干擾。
    /// </summary>
    [Fact]
    public async Task 不同商家的可用餘額與佔用額互不干擾()
    {
        Merchant otherMerchant = _merchants.Add("商家B");
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        SeedMerchantPayable(ledgerRepo, 10000); // 商家 MerchantId 有 10000 可撥
        ledgerRepo.Add(LedgerTransaction.Create("Payment", 1, new List<LedgerEntry> {
            LedgerEntry.Debit("psp-clearing-account", new Money(500, "TWD")),
            LedgerEntry.Credit("merchant-payable", new Money(500, "TWD"), merchantId: otherMerchant.Id),
        })); // 商家 otherMerchantId 只有 500 可撥

        var handler = CreateHandler(reservationRepo, payoutRequestRepo, ledgerRepo);

        // 商家 MerchantId 先撥走 9000，理論上不該影響商家 otherMerchantId 的額度。
        var first = await handler.Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 9000, "TWD", "idem-5"), CancellationToken.None);
        Assert.True(first.Success);

        // 商家 otherMerchantId 只有 500 可撥，請 600 應該被拒絕——如果兩個商家共用同一份
        // Reservation/餘額查詢，這裡會誤判成「還有 10000-9000=1000 可撥」而放行。
        var second = await handler.Handle(new CreatePayoutRequestCommand(otherMerchant.PublicId, 600, "TWD", "idem-6"), CancellationToken.None);
        Assert.False(second.Success);

        // 商家 otherMerchantId 請 400（在它自己 500 額度內）應該成功。
        var third = await handler.Handle(new CreatePayoutRequestCommand(otherMerchant.PublicId, 400, "TWD", "idem-7"), CancellationToken.None);
        Assert.True(third.Success);
    }

    [Fact]
    public async Task 商家PublicId不存在時回錯誤且不佔用不建立請求()
    {
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        var result = await CreateHandler(reservationRepo, payoutRequestRepo, ledgerRepo)
            .Handle(new CreatePayoutRequestCommand(Guid.NewGuid(), 1000, "TWD", "idem-unknown"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.PayoutRequestId);
        Assert.Equal("Merchant not found", result.ErrorMessage);
    }

    [Fact]
    public async Task 全域撥款關閉時不收新撥款_不佔用額度()
    {
        var ledgerRepo = new InMemoryLedgerRepository();
        SeedMerchantPayable(ledgerRepo, 10000);
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var payoutRepo = new InMemoryPayoutRequestRepository();
        var gate = new InMemoryPayoutGate();
        gate.Close("DB 疑似被還原");

        var result = await CreateHandler(reservationRepo, payoutRepo, ledgerRepo, gate: gate).Handle(
            new CreatePayoutRequestCommand(_merchant.PublicId, 5000, "TWD", "gate-1"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("closed", result.ErrorMessage);
        Assert.Equal(0, (await reservationRepo.GetOrCreateAsync(_merchant.Id, "TWD")).ReservedAmountMinorUnit);
    }

    [Fact]
    public async Task 商家撥款被守恆檢查關閉時不收新撥款_其他商家不受影響()
    {
        var other = _merchants.Add("商家B");
        _merchant.BlockPayouts("等式不成立");
        var ledgerRepo = new InMemoryLedgerRepository();
        SeedMerchantPayable(ledgerRepo, 10000);
        ledgerRepo.Add(LedgerTransaction.Create("Payment", 2, new List<LedgerEntry> {
            LedgerEntry.Debit("psp-clearing-account", new Money(10000, "TWD")),
            LedgerEntry.Credit("merchant-payable", new Money(10000, "TWD"), merchantId: other.Id),
        }));
        var handler = CreateHandler(new InMemoryPayoutReservationRepository(), new InMemoryPayoutRequestRepository(), ledgerRepo);

        var blocked = await handler.Handle(new CreatePayoutRequestCommand(_merchant.PublicId, 5000, "TWD", "blk-1"), CancellationToken.None);
        var fine = await handler.Handle(new CreatePayoutRequestCommand(other.PublicId, 5000, "TWD", "blk-2"), CancellationToken.None);

        Assert.False(blocked.Success);
        Assert.Contains("blocked", blocked.ErrorMessage);
        Assert.True(fine.Success);
    }
}
