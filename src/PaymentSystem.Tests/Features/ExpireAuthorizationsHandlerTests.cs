using PaymentSystem.Api.Features.Commands.ExpireAuthorizations;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class ExpireAuthorizationsHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 8, 0, 0, TimeSpan.Zero);

    private static ExpireAuthorizationsHandler CreateHandler(InMemoryPaymentRepository paymentRepo) =>
        new(paymentRepo, new NoOpUnitOfWork(), new FixedClock(Now), new ActorContext());

    [Fact]
    public async Task 超過6天的Authorized付款會被釋放成Voided()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-7));
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(1, result.VoidedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task 未滿6天的Authorized付款不受影響()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-3));
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(0, result.VoidedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(PaymentStatus.Authorized, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task OnHold中的過期授權也會被取消_且凍結旗標原樣保留當稽核紀錄()
    {
        // 2026-10-21 決策 B：授權效期是發卡行端的時間限制，與我方是否凍結無關。
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-10));
        payment.SetOnHold(true, "AML:review");
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(1, result.VoidedCount);
        Assert.Equal(0, result.SkippedCount);
        var saved = paymentRepo.GetById(payment.Id)!;
        Assert.Equal(PaymentStatus.Voided, saved.Status);
        Assert.True(saved.IsOnHold);
        Assert.Equal("AML:review", saved.HoldReason);
    }

    [Fact]
    public void 使用者主動void在凍結中仍被擋_只有系統過期才放行()
    {
        var onHold = PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-10));
        onHold.SetOnHold(true, "AML:review");

        Assert.False(onHold.TryTransitionTo(PaymentStatus.Voided)); // 主動 void：維持現規則
        Assert.Equal(PaymentStatus.Authorized, onHold.Status);

        Assert.True(onHold.TryExpire()); // 系統過期：放行
        Assert.Equal(PaymentStatus.Voided, onHold.Status);
    }

    [Theory]
    [InlineData(PaymentStatus.Captured)]
    [InlineData(PaymentStatus.Voided)]
    [InlineData(PaymentStatus.Failed)]
    public void 非Authorized狀態不能被系統過期(PaymentStatus status)
    {
        var payment = PaymentBuilder.InStatus(status, authorizedAt: Now.AddDays(-10));

        Assert.False(payment.TryExpire());
        Assert.Equal(status, payment.Status);
    }

    [Fact]
    public async Task 候選超過一批時會分多批處理完_游標不漏不重()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payments = Enumerable.Range(0, 7)
            .Select(i => PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-7).AddMinutes(i)))
            .ToList();
        payments.ForEach(paymentRepo.Save);

        var handler = new ExpireAuthorizationsHandler(paymentRepo, new NoOpUnitOfWork(), new FixedClock(Now), new ActorContext()) { BatchSize = 3 };
        var result = await handler.Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(7, result.VoidedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.All(payments, p => Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(p.Id)!.Status));
    }

    [Fact]
    public async Task 授權時間相同的多筆靠Id決勝_分批邊界不漏筆()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var sameTime = Now.AddDays(-7);
        var payments = Enumerable.Range(0, 5)
            .Select(_ => PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: sameTime))
            .ToList();
        payments.ForEach(paymentRepo.Save);

        var handler = new ExpireAuthorizationsHandler(paymentRepo, new NoOpUnitOfWork(), new FixedClock(Now), new ActorContext()) { BatchSize = 2 };
        var result = await handler.Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(5, result.VoidedCount);
        Assert.All(payments, p => Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(p.Id)!.Status));
    }

    [Fact]
    public async Task 已Captured的付款不在候選集合中不受影響()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, authorizedAt: Now.AddDays(-10));
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(0, result.VoidedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(PaymentStatus.Captured, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task 過期批次把稽核原因碼標成授權過期_不是商家主動取消()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        paymentRepo.Save(PaymentBuilder.InStatus(PaymentStatus.Authorized, authorizedAt: Now.AddDays(-7)));
        var actorContext = new ActorContext();

        var handler = new ExpireAuthorizationsHandler(paymentRepo, new NoOpUnitOfWork(), new FixedClock(Now), actorContext);
        await handler.Handle(new ExpireAuthorizationsCommand(), CancellationToken.None);

        Assert.Equal(AuditReasonCode.AuthorizationExpired, actorContext.ReasonOverride);
    }
}
