using PaymentSystem.Api.Features.Commands.CapturePayment;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class CapturePaymentHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static CapturePaymentHandler CreateHandler(
        InMemoryPaymentRepository paymentRepo, InMemoryLedgerRepository ledgerRepo, InMemoryOutboxRepository? outboxRepo = null) =>
        new(paymentRepo, ledgerRepo, outboxRepo ?? new InMemoryOutboxRepository(),
            new IdempotencyGuard(new InMemoryIdempotencyStore(), new FixedClock(Now)), new NoOpUnitOfWork());

    [Fact]
    public async Task Capture成功時記入psp處理成本分錄且借貸平衡()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var ledgerRepo = new InMemoryLedgerRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, amount: new Money(10000, "TWD"), fee: new Money(300, "TWD"));
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo, ledgerRepo)
            .Handle(new CapturePaymentCommand(payment.PublicId, "idem-capture-1"), CancellationToken.None);

        Assert.True(result.Success);
        LedgerTransaction transaction = Assert.Single(ledgerRepo.All);
        Assert.Equal(5, transaction.Entries.Count); // 原3筆 + psp-processing-cost 一組(debit+credit)

        var costEntry = Assert.Single(transaction.Entries, e => e.AccountId == "psp-processing-cost");
        Assert.Equal(LedgerDirection.Debit, costEntry.Direction);
        Assert.Equal(250, costEntry.AmountMinorUnit); // 10000 * 250bp / 10000 = 250

        long debitTotal = transaction.Entries.Where(e => e.Direction == LedgerDirection.Debit).Sum(e => e.AmountMinorUnit);
        long creditTotal = transaction.Entries.Where(e => e.Direction == LedgerDirection.Credit).Sum(e => e.AmountMinorUnit);
        Assert.Equal(debitTotal, creditTotal); // LedgerTransaction.Create 本身也會擋，這裡多一層意圖明確的斷言
    }

    [Fact]
    public async Task platformFeeRevenue金額不受psp處理成本影響()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var ledgerRepo = new InMemoryLedgerRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, amount: new Money(10000, "TWD"), fee: new Money(300, "TWD"));
        paymentRepo.Save(payment);

        await CreateHandler(paymentRepo, ledgerRepo).Handle(new CapturePaymentCommand(payment.PublicId, "idem-capture-2"), CancellationToken.None);

        LedgerTransaction transaction = Assert.Single(ledgerRepo.All);
        LedgerEntry feeEntry = Assert.Single(transaction.Entries, e => e.AccountId == "platform-fee-revenue");
        Assert.Equal(300, feeEntry.AmountMinorUnit); // 我方跟商家收的費用，跟PSP成本是兩筆獨立事實
    }

    [Fact]
    public async Task Capture成功時同一個交易寫一筆給商家的Outbox事件()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var outboxRepo = new InMemoryOutboxRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, amount: new Money(10000, "TWD"), fee: new Money(300, "TWD"));
        paymentRepo.Save(payment);

        await CreateHandler(paymentRepo, new InMemoryLedgerRepository(), outboxRepo)
            .Handle(new CapturePaymentCommand(payment.PublicId, "idem-capture-outbox"), CancellationToken.None);

        var message = Assert.Single(outboxRepo.Items);
        Assert.Equal("payment.captured", message.EventType);
        Assert.Equal(payment.MerchantId, message.MerchantId);
        Assert.Contains(payment.PublicId.ToString(), message.Payload);
    }

    [Fact]
    public async Task Capture失敗時不寫Outbox事件()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var outboxRepo = new InMemoryOutboxRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Voided);
        paymentRepo.Save(payment);

        await CreateHandler(paymentRepo, new InMemoryLedgerRepository(), outboxRepo)
            .Handle(new CapturePaymentCommand(payment.PublicId, "idem-capture-fail"), CancellationToken.None);

        Assert.Empty(outboxRepo.Items);
    }

    [Theory]
    [InlineData(10000, 0, 4, 250)]
    [InlineData(1, 0, 2, 0)]
    [InlineData(100, 100, 4, 2)]
    public async Task ZeroFeeOrNet_ProducesOnlyPositiveBalancedEntries(long amount, long fee, int count, long cost)
    {
        var payments = new InMemoryPaymentRepository();
        var ledger = new InMemoryLedgerRepository();
        var outbox = new InMemoryOutboxRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, new Money(amount, "TWD"), new Money(fee, "TWD"));
        payments.Save(payment);
        var handler = CreateHandler(payments, ledger, outbox);
        var command = new CapturePaymentCommand(payment.PublicId, "zero");
        Assert.True((await handler.Handle(command, default)).Success);
        Assert.True((await handler.Handle(command, default)).Success);
        var entries = Assert.Single(ledger.All).Entries;
        Assert.Equal(count, entries.Count);
        Assert.All(entries, e => Assert.True(e.AmountMinorUnit > 0));
        Assert.Equal(amount - fee, entries.Where(e => e.AccountId == "merchant-payable").Sum(e => e.AmountMinorUnit));
        Assert.Equal(fee, entries.Where(e => e.AccountId == "platform-fee-revenue").Sum(e => e.AmountMinorUnit));
        Assert.Equal(cost, entries.Where(e => e.AccountId == "psp-processing-cost").Sum(e => e.AmountMinorUnit));
        foreach (var currency in entries.GroupBy(e => e.Currency))
            Assert.Equal(currency.Where(e => e.Direction == LedgerDirection.Debit).Sum(e => e.AmountMinorUnit),
                currency.Where(e => e.Direction == LedgerDirection.Credit).Sum(e => e.AmountMinorUnit));
        Assert.Single(outbox.Items);
    }

    [Fact]
    public async Task SameMerchantSameCaptureKeyDifferentPayment_IsRejected()
    {
        var payments = new InMemoryPaymentRepository();
        var ledger = new InMemoryLedgerRepository();
        var a = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        var b = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payments.Save(a); payments.Save(b);
        var handler = CreateHandler(payments, ledger);
        await handler.Handle(new CapturePaymentCommand(a.PublicId, "same"), default);
        await Assert.ThrowsAsync<IdempotencyKeyReusedException>(() => handler.Handle(new CapturePaymentCommand(b.PublicId, "same"), default));
        Assert.Single(ledger.All);
        Assert.Equal(PaymentStatus.Authorized, b.Status);
    }
}
