using Microsoft.Extensions.Logging.Abstractions;

using PaymentSystem.Api.Features.Commands.RunReconciliation;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Domain.Reconciliation;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

public class RunReconciliationHandlerTests
{
    private static readonly DateOnly BatchDate = new(2026, 9, 16);
    private static readonly DateTimeOffset WindowStart = new(2026, 9, 16, 0, 0, 0, TimeSpan.Zero);

    private static RunReconciliationHandler CreateHandler(
        InMemoryPaymentRepository paymentRepository,
        InMemoryReconciliationRepository reconciliationRepository,
        FakePspSettlementReportClient pspClient) =>
        new(paymentRepository, reconciliationRepository, pspClient, reconciliationRepository,
            new FixedClock(WindowStart.AddHours(13)), NullLogger<RunReconciliationHandler>.Instance);

    [Fact]
    public async Task 金額相符不寫入覆核佇列()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        pspClient.SetReport(BatchDate, new PspSettlementReport(1, payment.AmountMinorUnit, payment.Currency,
            [new PspSettlementLine(payment.PspTransactionId, payment.AmountMinorUnit, payment.Currency)]));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.MatchedCount);
        Assert.Equal(0, result.LocalOnlyCount + result.RemoteOnlyCount + result.AmountMismatchCount);
        Assert.Empty(reconciliationRepo.Committed);
    }

    [Fact]
    public async Task 你有對方沒有_主動查詢仍查無_寫入LocalOnly()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, payment.Currency, []));
        pspClient.SetQueryResult(payment.PspTransactionId, null); // 主動查詢，PSP也查無此筆

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.LocalOnlyCount);
        var discrepancy = Assert.Single(reconciliationRepo.Committed);
        Assert.Equal(DiscrepancyType.LocalOnly, discrepancy.Type);
        Assert.Equal(payment.Id, discrepancy.PaymentId);
        Assert.Null(discrepancy.ActualAmountMinorUnit);
    }

    [Fact]
    public async Task 你有對方沒有_主動查詢PSP確認有_視為時間差不寫入()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, payment.Currency, []));
        pspClient.SetQueryResult(payment.PspTransactionId,
            new PspTransactionQueryResult(payment.PspTransactionId, true, payment.AmountMinorUnit, payment.Currency));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(0, result.LocalOnlyCount);
        Assert.Empty(reconciliationRepo.Committed);
    }

    [Fact]
    public async Task 對方有你沒有_寫入RemoteOnly()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        const string unknownTxnId = "psp_unknown_txn";
        pspClient.SetReport(BatchDate, new PspSettlementReport(1, 500, "TWD", [new PspSettlementLine(unknownTxnId, 500, "TWD")]));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.RemoteOnlyCount);
        var discrepancy = Assert.Single(reconciliationRepo.Committed);
        Assert.Equal(DiscrepancyType.RemoteOnly, discrepancy.Type);
        Assert.Null(discrepancy.PaymentId);
        Assert.Equal(unknownTxnId, discrepancy.PspTransactionId);
    }

    [Fact]
    public async Task 金額不同_寫入AmountMismatch()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(
            PaymentStatus.Captured, amount: new Money(1000, "TWD"), capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        const long pspReportedAmount = 900; // 對不上
        pspClient.SetReport(BatchDate, new PspSettlementReport(1, pspReportedAmount, payment.Currency,
            [new PspSettlementLine(payment.PspTransactionId, pspReportedAmount, payment.Currency)]));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.AmountMismatchCount);
        var discrepancy = Assert.Single(reconciliationRepo.Committed);
        Assert.Equal(DiscrepancyType.AmountMismatch, discrepancy.Type);
        Assert.Equal(1000, discrepancy.ExpectedAmountMinorUnit);
        Assert.Equal(900, discrepancy.ActualAmountMinorUnit);
    }

    [Fact]
    public async Task 報表完整性檢查失敗時整批中止不逐筆比對()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        // 宣告120筆、實際只給0筆——模擬分頁API只抓到一部分的殘缺報表。
        pspClient.SetReport(BatchDate, new PspSettlementReport(120, 999999, payment.Currency, []));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("ReportIncomplete", result.FailureReason);
        Assert.Empty(reconciliationRepo.Committed); // 完全沒有逐筆比對，連本來會查到的LocalOnly都沒寫
    }

    [Fact]
    public async Task 批次重跑同一筆差異不會重複寫入()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);

        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, payment.Currency, []));
        pspClient.SetQueryResult(payment.PspTransactionId, null);

        var handler = CreateHandler(paymentRepo, reconciliationRepo, pspClient);

        await handler.Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);
        var secondRun = await handler.Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(secondRun.Success);
        Assert.Equal(0, secondRun.LocalOnlyCount); // 第二次重跑沒有新事件——已經記過的差異不該被算成新的一筆
        Assert.Single(reconciliationRepo.Committed); // 兩次批次跑完仍只有一筆——UNIQUE鍵擋下重複寫入
    }

    // ── 2026-10-21 分桶（design/07-reconciliation-scale.md）──

    /// <summary>找兩個落在不同桶的 PspTransactionId，用來驗證跨桶仍各自正確。</summary>
    private static (string A, string B) TwoTxnIdsInDifferentBuckets()
    {
        const string a = "psp_bucket_a";
        for (int i = 0; ; i++)
        {
            string b = $"psp_bucket_b{i}";
            if (ReconciliationBuckets.For(a) != ReconciliationBuckets.For(b))
            {
                return (a, b);
            }
        }
    }

    [Fact]
    public void 分桶函式穩定且落在範圍內_已知測試向量()
    {
        // FNV-1a 32 位元的公開測試向量：""→0x811C9DC5，"a"→0xE40C292C；桶數 64 取低 6 位元。
        Assert.Equal((int)(0x811C9DC5u % ReconciliationBuckets.Count), ReconciliationBuckets.For(""));
        Assert.Equal((int)(0xE40C292Cu % ReconciliationBuckets.Count), ReconciliationBuckets.For("a"));
        Assert.Equal(ReconciliationBuckets.For("psp_x"), ReconciliationBuckets.For("psp_x"));
    }

    [Fact]
    public void Payment建立時就算好分桶編號()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Created, pspTransactionId: "psp_bucket_check");

        Assert.Equal(ReconciliationBuckets.For("psp_bucket_check"), payment.PspBucket);
    }

    [Fact]
    public async Task 落在不同桶的交易各自比對正確_孤兒也在自己那一桶被找出()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();
        var (txnA, txnB) = TwoTxnIdsInDifferentBuckets();

        var matchedPayment = PaymentBuilder.InStatus(
            PaymentStatus.Captured, pspTransactionId: txnA, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(matchedPayment);

        // txnB 只出現在報表、我方沒有 → 孤兒（RemoteOnly），由 txnB 自己的桶認領
        pspClient.SetReport(BatchDate, new PspSettlementReport(2, matchedPayment.AmountMinorUnit + 500, matchedPayment.Currency,
        [
            new PspSettlementLine(txnA, matchedPayment.AmountMinorUnit, matchedPayment.Currency),
            new PspSettlementLine(txnB, 500, matchedPayment.Currency),
        ]));

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, result.MatchedCount);
        Assert.Equal(1, result.RemoteOnlyCount);
        Assert.Equal(ReconciliationBuckets.Count, result.BucketsProcessed);
        var discrepancy = Assert.Single(reconciliationRepo.Committed);
        Assert.Equal(txnB, discrepancy.PspTransactionId);
    }

    [Fact]
    public async Task 已完成的桶重跑時整桶跳過_不重新處理()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();
        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, "TWD", []));

        var handler = CreateHandler(paymentRepo, reconciliationRepo, pspClient);
        var first = await handler.Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);
        var second = await handler.Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.Equal(ReconciliationBuckets.Count, first.BucketsProcessed);
        Assert.Equal(0, second.BucketsProcessed);
        Assert.Equal(ReconciliationBuckets.Count, second.BucketsSkipped);
        Assert.All(reconciliationRepo.BucketRuns, r => Assert.Equal(BucketRunStatus.Done, r.Status));
    }

    [Fact]
    public async Task 認領逾時的桶可重新認領_重做不重複寫差異()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);
        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, payment.Currency, []));
        pspClient.SetQueryResult(payment.PspTransactionId, null);

        // 模擬上一個 worker 做到一半 crash：這桶停在 Claimed（1 小時前），而且差異已經寫進去了。
        var now = WindowStart.AddHours(13);
        reconciliationRepo.AddBucketRun(ReconciliationBucketRun.Claim(BatchDate, payment.PspBucket, now.AddHours(-1)));
        reconciliationRepo.Add(ReconciliationDiscrepancy.LocalOnly(
            payment.Id, payment.PspTransactionId, payment.Amount, BatchDate, now.AddHours(-1)));
        await reconciliationRepo.SaveChangesAsync();

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(ReconciliationBuckets.Count, result.BucketsProcessed); // 逾時的桶被重新認領並做完
        Assert.Equal(0, result.LocalOnlyCount); // 差異早已記過，不算新事件
        Assert.Single(reconciliationRepo.Committed); // UNIQUE 鍵擋住重複寫入
    }

    [Fact]
    public async Task 仍在時限內被別的worker認領的桶不處理()
    {
        var paymentRepo = new InMemoryPaymentRepository();
        var reconciliationRepo = new InMemoryReconciliationRepository();
        var pspClient = new FakePspSettlementReportClient();

        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured, capturedAt: WindowStart.AddHours(10));
        paymentRepo.Save(payment);
        pspClient.SetReport(BatchDate, new PspSettlementReport(0, 0, payment.Currency, []));
        pspClient.SetQueryResult(payment.PspTransactionId, null);

        // 這桶 5 分鐘前才被認領，還在 30 分鐘時限內 → 別的 worker 正在處理，這次不碰。
        var now = WindowStart.AddHours(13);
        reconciliationRepo.AddBucketRun(ReconciliationBucketRun.Claim(BatchDate, payment.PspBucket, now.AddMinutes(-5)));
        await reconciliationRepo.SaveChangesAsync();

        var result = await CreateHandler(paymentRepo, reconciliationRepo, pspClient)
            .Handle(new RunReconciliationCommand(BatchDate), CancellationToken.None);

        Assert.Equal(1, result.BucketsSkipped);
        Assert.Equal(ReconciliationBuckets.Count - 1, result.BucketsProcessed);
        Assert.Empty(reconciliationRepo.Committed); // 該桶的 LocalOnly 沒被這次處理
    }
}
