using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Refunds;

using Xunit;

namespace PaymentSystem.Tests.Domain.Refunds;

public class RefundTests
{
    private static Refund NewPending() =>
        new(paymentId: 1, new Money(500, "TWD"));

    [Fact]
    public void 建立時狀態一定是Pending()
    {
        var refund = NewPending();
        Assert.Equal(RefundStatus.Pending, refund.Status);
        Assert.Null(refund.ResolvedAt);
    }

    [Fact]
    public void 金額不可為零或負數()
    {
        Assert.Throws<ArgumentException>(() => new Refund(1, new Money(0, "TWD")));
        Assert.Throws<ArgumentException>(() => new Refund(1, new Money(-10, "TWD")));
    }

    [Theory]
    [InlineData(RefundStatus.Succeeded)]
    [InlineData(RefundStatus.Failed)]
    public void Pending可以轉到終態(RefundStatus target)
    {
        var refund = NewPending();
        var result = refund.TryTransitionTo(target);

        Assert.True(result);
        Assert.Equal(target, refund.Status);
        Assert.NotNull(refund.ResolvedAt);
    }

    [Fact]
    public void 終態不能再轉換()
    {
        var refund = NewPending();
        refund.TryTransitionTo(RefundStatus.Succeeded);

        Assert.False(refund.TryTransitionTo(RefundStatus.Failed));
        Assert.Equal(RefundStatus.Succeeded, refund.Status);
    }

    [Fact]
    public void 不能轉回Pending()
    {
        var refund = NewPending();
        Assert.False(refund.TryTransitionTo(RefundStatus.Pending));
    }
}
