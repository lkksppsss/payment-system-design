using PaymentSystem.Api.Features.Commands.VoidPayment;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class VoidPaymentHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static VoidPaymentHandler CreateHandler(InMemoryPaymentRepository paymentRepo, InMemoryIdempotencyStore? idemStore = null) =>
        new(paymentRepo, new IdempotencyGuard(idemStore ?? new InMemoryIdempotencyStore(), new FixedClock(Now)), new NoOpUnitOfWork());

    [Fact]
    public async Task Authorized付款可以取消()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new VoidPaymentCommand(payment.PublicId, "idem-1"), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task 已Captured的付款不能取消()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured);
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new VoidPaymentCommand(payment.PublicId, "idem-2"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(PaymentStatus.Captured, paymentRepo.GetById(payment.Id)!.Status); // 沒被誤改
    }

    [Fact]
    public async Task OnHold中的授權不能取消()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "AML:review");
        paymentRepo.Save(payment);

        var result = await CreateHandler(paymentRepo).Handle(new VoidPaymentCommand(payment.PublicId, "idem-3"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("on hold", result.ErrorMessage);
        Assert.Equal(PaymentStatus.Authorized, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task 同key重送直接回放不重複處理()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);
        var idemStore = new InMemoryIdempotencyStore();
        var handler = CreateHandler(paymentRepo, idemStore);

        var first = await handler.Handle(new VoidPaymentCommand(payment.PublicId, "idem-4"), CancellationToken.None);
        var second = await handler.Handle(new VoidPaymentCommand(payment.PublicId, "idem-4"), CancellationToken.None);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(payment.Id)!.Status);
    }

    [Fact]
    public async Task 找不到付款回錯誤()
    {
        var paymentRepo = new InMemoryPaymentRepository();

        var result = await CreateHandler(paymentRepo).Handle(new VoidPaymentCommand(Guid.NewGuid(), "idem-5"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("Payment not found", result.ErrorMessage);
    }
}
