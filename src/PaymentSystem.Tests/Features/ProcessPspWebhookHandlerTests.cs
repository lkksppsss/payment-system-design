using PaymentSystem.Api.Features.Commands.ProcessPspWebhook;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Notifications;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class ProcessPspWebhookHandlerTests
{
    private static ProcessPspWebhookHandler CreateHandler(
        InMemoryPaymentRepository paymentRepo, FakeWebhookSignatureVerifier? verifier = null, InMemoryIdempotencyStore? idemStore = null,
        InMemoryMerchantNotificationRepository? notificationRepo = null, ActorContext? actorContext = null, InMemoryOutboxRepository? outboxRepo = null) =>
        new(paymentRepo, verifier ?? new FakeWebhookSignatureVerifier(),
            new IdempotencyGuard(idemStore ?? new InMemoryIdempotencyStore(), new FixedClock(DateTimeOffset.UtcNow)),
            notificationRepo ?? new InMemoryMerchantNotificationRepository(), outboxRepo ?? new InMemoryOutboxRepository(), actorContext ?? new ActorContext(), new NoOpUnitOfWork());

    [Fact]
    public async Task 簽章無效直接擋下不處理()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var verifier = new FakeWebhookSignatureVerifier { ShouldVerify = false };
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand(
            "raw", "bad-signature", new PspWebhookEvent("evt-1", "payment.aml_frozen", payment.PublicId, "sanctions_hit"));

        var result = await CreateHandler(paymentRepo, verifier).Handle(command, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(401, result.StatusCode);
        Assert.False(paymentRepo.GetById(payment.Id)!.IsOnHold); // 完全沒被處理
    }

    [Fact]
    public async Task AML凍結事件把付款設成OnHold()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand(
            "raw", "sig", new PspWebhookEvent("evt-2", "payment.aml_frozen", payment.PublicId, "sanctions_hit"));

        var result = await CreateHandler(paymentRepo).Handle(command, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(200, result.StatusCode);
        var updated = paymentRepo.GetById(payment.Id)!;
        Assert.True(updated.IsOnHold);
        Assert.Contains("sanctions_hit", updated.HoldReason);
    }

    [Fact]
    public async Task AML解除事件釋放OnHold()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "AML:sanctions_hit");
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-3", "payment.aml_cleared", payment.PublicId, null));

        var result = await CreateHandler(paymentRepo).Handle(command, CancellationToken.None);

        Assert.True(result.Success);
        Assert.False(paymentRepo.GetById(payment.Id)!.IsOnHold);
    }

    [Fact]
    public async Task 未知事件類型回200不視為錯誤()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-4", "payment.something_unheard_of", Guid.NewGuid(), null));

        var result = await CreateHandler(paymentRepo).Handle(command, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(200, result.StatusCode);
    }

    [Fact]
    public async Task 找不到對應付款回400()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-5", "payment.aml_frozen", Guid.NewGuid(), "reason"));

        var result = await CreateHandler(paymentRepo).Handle(command, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
    }

    [Fact]
    public async Task 同EventId重送直接回放不重複處理()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);
        var idemStore = new InMemoryIdempotencyStore();
        var handler = CreateHandler(paymentRepo, idemStore: idemStore);

        var command = new ProcessPspWebhookCommand(
            "raw", "sig", new PspWebhookEvent("evt-6", "payment.aml_frozen", payment.PublicId, "sanctions_hit"));

        var first = await handler.Handle(command, CancellationToken.None);
        var second = await handler.Handle(command, CancellationToken.None);

        Assert.Equal(first.Success, second.Success);
        Assert.Equal(first.StatusCode, second.StatusCode);
    }
    [Fact]
    public async Task 凍結中被過期取消的付款收到AML解除_不改狀態並通知商家重新授權()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var notificationRepo = new InMemoryMerchantNotificationRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "AML:sanctions_hit");
        payment.TryExpire(); // 過期批次：凍結中也取消，IsOnHold 原樣保留
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-7", "payment.aml_cleared", payment.PublicId, null));

        var result = await CreateHandler(paymentRepo, notificationRepo: notificationRepo).Handle(command, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(200, result.StatusCode); // 回 200，PSP 不必重送
        Assert.Equal(PaymentStatus.Voided, paymentRepo.GetById(payment.Id)!.Status); // 終態不動
        var notification = Assert.Single(notificationRepo.Items);
        Assert.Equal(payment.Id, notification.PaymentId);
        Assert.Equal(payment.MerchantId, notification.MerchantId);
        Assert.Equal(MerchantNotificationType.ReauthorizationRequired, notification.Type);
    }

    [Fact]
    public async Task PSP用不同EventId重送同一個解除事件_只通知一次()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var notificationRepo = new InMemoryMerchantNotificationRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "AML:sanctions_hit");
        payment.TryExpire();
        paymentRepo.Save(payment);
        var handler = CreateHandler(paymentRepo, notificationRepo: notificationRepo);

        await handler.Handle(new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-8a", "payment.aml_cleared", payment.PublicId, null)), CancellationToken.None);
        await handler.Handle(new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-8b", "payment.aml_cleared", payment.PublicId, null)), CancellationToken.None);

        Assert.Single(notificationRepo.Items);
    }

    [Fact]
    public async Task 已Voided但不是凍結中過期的付款收到AML解除_維持400不通知()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var notificationRepo = new InMemoryMerchantNotificationRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Voided); // 主動 void：沒有 IsOnHold
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-9", "payment.aml_cleared", payment.PublicId, null));

        var result = await CreateHandler(paymentRepo, notificationRepo: notificationRepo).Handle(command, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Empty(notificationRepo.Items);
    }

    [Fact]
    public async Task 驗簽通過後操作者設成PSP_webhook加event_ID()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        paymentRepo.Save(payment);
        var actorContext = new ActorContext();

        var command = new ProcessPspWebhookCommand(
            "raw", "sig", new PspWebhookEvent("evt-actor", "payment.aml_frozen", payment.PublicId, "sanctions_hit"));
        await CreateHandler(paymentRepo, actorContext: actorContext).Handle(command, CancellationToken.None);

        Assert.Equal(ActorType.PspWebhook, actorContext.Current.Type);
        Assert.Equal("evt-actor", actorContext.Current.Id);
    }

    [Fact]
    public async Task 簽章無效時不設定操作者()
    {
        var actorContext = new ActorContext();
        var verifier = new FakeWebhookSignatureVerifier { ShouldVerify = false };

        var command = new ProcessPspWebhookCommand(
            "raw", "bad", new PspWebhookEvent("evt-bad", "payment.aml_frozen", Guid.NewGuid(), null));
        await CreateHandler(new InMemoryPaymentRepository(), verifier, actorContext: actorContext).Handle(command, CancellationToken.None);

        Assert.False(actorContext.IsSet);
    }

    [Fact]
    public async Task 解凍打到已過期付款時_同時寫Outbox事件讓搬運程序送給商家()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var outboxRepo = new InMemoryOutboxRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "AML:sanctions_hit");
        payment.TryExpire();
        paymentRepo.Save(payment);

        var command = new ProcessPspWebhookCommand("raw", "sig", new PspWebhookEvent("evt-outbox", "payment.aml_cleared", payment.PublicId, null));
        await CreateHandler(paymentRepo, outboxRepo: outboxRepo).Handle(command, CancellationToken.None);

        var message = Assert.Single(outboxRepo.Items);
        Assert.Equal("payment.reauthorization_required", message.EventType);
        Assert.Equal(payment.MerchantId, message.MerchantId);
    }
}
