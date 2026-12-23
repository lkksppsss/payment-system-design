using PaymentSystem.Api.Features.Commands.CompleteRefund;
using PaymentSystem.Api.Features.Commands.CreateRefund;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class RefundLifecycleTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    [InlineData(10000)]
    public async Task Refund_ReplaysAndReleasesFailedReservation_WithoutDuplicateEntries(long fee)
    {
        var payments = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, new Money(10000, "TWD"), new Money(fee, "TWD"));
        payments.Save(payment);
        var refunds = new InMemoryRefundRepository();
        var ledger = new InMemoryLedgerRepository();
        var unit = new NoOpUnitOfWork();
        var create = new CreateRefundHandler(payments, refunds,
            new IdempotencyGuard(new InMemoryIdempotencyStore(), new FixedClock(DateTimeOffset.UtcNow)), unit);
        var complete = new CompleteRefundHandler(payments, refunds, ledger, unit);
        Task<CreateRefundResult> Reserve(long amount, string key) =>
            create.Handle(new CreateRefundCommand(payment.PublicId, amount, "TWD", key), default);

        var first = await Reserve(4000, "a");
        Assert.True(first.Success);
        Assert.Equal(first, await Reserve(4000, "a"));
        Assert.False((await Reserve(6001, "over")).Success);
        var failed = await Reserve(6000, "fail");
        Assert.True((await complete.Handle(new CompleteRefundCommand(failed.RefundId!.Value, false), default)).Success);
        Assert.Equal(4000, payment.AmountRefundedMinorUnit);
        Assert.Empty(ledger.All);

        var second = await Reserve(6000, "b");
        Assert.True(second.Success);
        foreach (var refund in new[] { first, second })
        {
            var cmd = new CompleteRefundCommand(refund.RefundId!.Value, true);
            Assert.True((await complete.Handle(cmd, default)).Success);
            Assert.True((await complete.Handle(cmd, default)).Success);
        }
        Assert.False((await Reserve(1, "exhausted")).Success);
        Assert.Equal(10000, payment.AmountRefundedMinorUnit);
        Assert.Equal(2, ledger.All.Count);
        var entries = ledger.All.SelectMany(t => t.Entries).ToList();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, e => Assert.Equal("TWD", e.Currency));
        Assert.Equal(10000, entries.Where(e => e.AccountId == "merchant-payable" && e.Direction == LedgerDirection.Debit).Sum(e => e.AmountMinorUnit));
        Assert.Equal(10000, entries.Where(e => e.AccountId == "psp-clearing-account" && e.Direction == LedgerDirection.Credit).Sum(e => e.AmountMinorUnit));
    }
}
