using System.Text.Json;

using PaymentSystem.Api.Features.Queries.GetPayment;
using PaymentSystem.Domain.Merchants;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Features;

/// <summary>
/// 雙 ID 策略（2026-10-21，design/07-id-strategy-and-single-node.md）：內部 bigint 主鍵只在內部使用，
/// 對外一律只出現 PublicId（隨機 Guid、不可枚舉）。
/// </summary>
public class PublicIdTests
{
    [Fact]
    public void 每個對外實體建立時都產生不為空且彼此不同的PublicId()
    {
        var p1 = PaymentBuilder.InStatus(PaymentStatus.Created);
        var p2 = PaymentBuilder.InStatus(PaymentStatus.Created);
        var m1 = new Merchant("A");
        var m2 = new Merchant("B");

        Assert.NotEqual(Guid.Empty, p1.PublicId);
        Assert.NotEqual(p1.PublicId, p2.PublicId);
        Assert.NotEqual(Guid.Empty, m1.PublicId);
        Assert.NotEqual(m1.PublicId, m2.PublicId);
    }

    [Fact]
    public void 內部Id存檔前是0_存檔後由資料庫產生的遞增bigint取代()
    {
        var repo = new InMemoryPaymentRepository();
        var first = PaymentBuilder.InStatus(PaymentStatus.Created);
        var second = PaymentBuilder.InStatus(PaymentStatus.Created);
        Assert.Equal(0, first.Id);

        repo.Save(first);
        repo.Save(second);

        Assert.True(first.Id > 0);
        Assert.Equal(first.Id + 1, second.Id); // 遞增，不是隨機
    }

    [Fact]
    public void 依PublicId查得到實體_找不到回null()
    {
        var repo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Created);
        repo.Save(payment);

        Assert.Same(payment, repo.GetByPublicId(payment.PublicId));
        Assert.Null(repo.GetByPublicId(Guid.NewGuid()));
    }

    [Fact]
    public async Task 查詢付款的回應只輸出PublicId_不洩漏內部bigint_Id()
    {
        var repo = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        repo.Save(payment);
        // 讓內部 Id 變成一個容易辨識的大數字，確認它不會出現在輸出裡。
        Assert.NotEqual(0, payment.Id);

        var view = await new GetPaymentHandler(repo).Handle(new GetPaymentQuery(payment.PublicId), CancellationToken.None);
        string json = JsonSerializer.Serialize(view);

        Assert.Equal(payment.PublicId, view!.Id);
        Assert.Contains(payment.PublicId.ToString(), json);
        Assert.DoesNotContain($"\"Id\":{payment.Id},", json);
        Assert.DoesNotContain("MerchantId", json);
    }
}
