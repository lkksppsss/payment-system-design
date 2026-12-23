using PaymentSystem.Api.Features.Commands.ConfirmPayoutRequest;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payouts;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class ConfirmPayoutRequestHandlerTests
{
    private const long MerchantId = 1; // 已存檔商家的內部 bigint Id

    private static ConfirmPayoutRequestHandler CreateHandler(
        InMemoryPayoutRequestRepository payoutRequestRepo,
        InMemoryPayoutReservationRepository reservationRepo,
        InMemoryLedgerRepository ledgerRepo) =>
        new(payoutRequestRepo, reservationRepo, ledgerRepo, new NoOpUnitOfWork());

    [Fact]
    public async Task Succeeded記入分錄且釋放佔用()
    {
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        var payoutRequest = new PayoutRequest(MerchantId, new Money(3000, "TWD"));
        payoutRequestRepo.Add(payoutRequest);
        var reservation = await reservationRepo.GetOrCreateAsync(MerchantId, "TWD");
        reservation.TryReserve(new Money(3000, "TWD"), new Money(3000, "TWD"));
        reservationRepo.Save(reservation);

        var result = await CreateHandler(payoutRequestRepo, reservationRepo, ledgerRepo)
            .Handle(new ConfirmPayoutRequestCommand(payoutRequest.PublicId, true), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(PayoutStatus.Succeeded, payoutRequestRepo.GetById(payoutRequest.Id)!.Status);

        LedgerTransaction transaction = Assert.Single(ledgerRepo.All);
        Assert.Equal(2, transaction.Entries.Count);
        var debit = Assert.Single(transaction.Entries, e => e.AccountId == "merchant-payable");
        Assert.Equal(LedgerDirection.Debit, debit.Direction);
        Assert.Equal(3000, debit.AmountMinorUnit);
        Assert.Equal(MerchantId, debit.MerchantId); // 撥款分錄沒有 PaymentId 可 join，MerchantId 必須直接掛著

        var reservationAfter = await reservationRepo.GetOrCreateAsync(MerchantId, "TWD");
        Assert.Equal(0, reservationAfter.Reserved.MinorUnit); // Succeeded 也要釋放
    }

    [Fact]
    public async Task Failed不記分錄但釋放佔用()
    {
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        var payoutRequest = new PayoutRequest(MerchantId, new Money(3000, "TWD"));
        payoutRequestRepo.Add(payoutRequest);
        var reservation = await reservationRepo.GetOrCreateAsync(MerchantId, "TWD");
        reservation.TryReserve(new Money(3000, "TWD"), new Money(3000, "TWD"));
        reservationRepo.Save(reservation);

        var result = await CreateHandler(payoutRequestRepo, reservationRepo, ledgerRepo)
            .Handle(new ConfirmPayoutRequestCommand(payoutRequest.PublicId, false), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(PayoutStatus.Failed, payoutRequestRepo.GetById(payoutRequest.Id)!.Status);
        Assert.Empty(ledgerRepo.All);

        var reservationAfter = await reservationRepo.GetOrCreateAsync(MerchantId, "TWD");
        Assert.Equal(0, reservationAfter.Reserved.MinorUnit);
    }

    [Fact]
    public async Task 已解決的PayoutRequest重複確認同結果視為成功()
    {
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        var payoutRequest = new PayoutRequest(MerchantId, new Money(3000, "TWD"));
        payoutRequestRepo.Add(payoutRequest);
        var reservation = await reservationRepo.GetOrCreateAsync(MerchantId, "TWD");
        reservation.TryReserve(new Money(3000, "TWD"), new Money(3000, "TWD"));
        reservationRepo.Save(reservation);
        var handler = CreateHandler(payoutRequestRepo, reservationRepo, ledgerRepo);

        await handler.Handle(new ConfirmPayoutRequestCommand(payoutRequest.PublicId, true), CancellationToken.None);
        var second = await handler.Handle(new ConfirmPayoutRequestCommand(payoutRequest.PublicId, true), CancellationToken.None);

        Assert.True(second.Success);
        Assert.Single(ledgerRepo.All); // 沒有重複記帳
    }

    [Fact]
    public async Task 找不到PayoutRequest回錯誤()
    {
        var payoutRequestRepo = new InMemoryPayoutRequestRepository();
        var reservationRepo = new InMemoryPayoutReservationRepository();
        var ledgerRepo = new InMemoryLedgerRepository();

        var result = await CreateHandler(payoutRequestRepo, reservationRepo, ledgerRepo)
            .Handle(new ConfirmPayoutRequestCommand(Guid.NewGuid(), true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("PayoutRequest not found", result.ErrorMessage);
    }
}
