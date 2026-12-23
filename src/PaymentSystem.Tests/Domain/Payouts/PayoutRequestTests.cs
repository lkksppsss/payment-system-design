using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payouts;

using Xunit;

namespace PaymentSystem.Tests.Domain.Payouts;

public class PayoutRequestTests
{
    private static PayoutRequest NewPending() => new(merchantId: 1, new Money(5000, "TWD"));

    [Fact]
    public void 建立時狀態一定是Pending()
    {
        var payoutRequest = NewPending();
        Assert.Equal(PayoutStatus.Pending, payoutRequest.Status);
        Assert.Null(payoutRequest.ResolvedAt);
    }

    [Fact]
    public void 金額不可為零或負數()
    {
        Assert.Throws<ArgumentException>(() => new PayoutRequest(1, new Money(0, "TWD")));
        Assert.Throws<ArgumentException>(() => new PayoutRequest(1, new Money(-10, "TWD")));
    }

    [Fact]
    public void MerchantId必須是已存檔商家的Id()
    {
        Assert.Throws<ArgumentException>(() => new PayoutRequest(0, new Money(5000, "TWD")));
    }

    [Theory]
    [InlineData(PayoutStatus.Succeeded)]
    [InlineData(PayoutStatus.Failed)]
    public void Pending可以轉到終態(PayoutStatus target)
    {
        var payoutRequest = NewPending();
        var result = payoutRequest.TryTransitionTo(target);

        Assert.True(result);
        Assert.Equal(target, payoutRequest.Status);
        Assert.NotNull(payoutRequest.ResolvedAt);
    }

    [Fact]
    public void 終態不能再轉換()
    {
        var payoutRequest = NewPending();
        payoutRequest.TryTransitionTo(PayoutStatus.Succeeded);

        Assert.False(payoutRequest.TryTransitionTo(PayoutStatus.Failed));
        Assert.Equal(PayoutStatus.Succeeded, payoutRequest.Status);
    }
}
