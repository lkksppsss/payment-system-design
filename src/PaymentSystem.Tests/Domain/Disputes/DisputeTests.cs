using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Disputes;

using Xunit;

namespace PaymentSystem.Tests.Domain.Disputes;

public class DisputeTests
{
    private static Dispute NewPending() => new(
        paymentId: 1,
        amount: new Money(1000, "TWD"),
        fee: new Money(450, "TWD"), // 固定手續費，跟爭議金額無關
        evidenceDueBy: DateTimeOffset.UtcNow.AddDays(7));

    [Fact]
    public void 建立時狀態一定是Pending()
    {
        var dispute = NewPending();
        Assert.Equal(DisputeStatus.Pending, dispute.Status);
    }

    [Fact]
    public void 手續費幣別必須跟爭議金額一致()
    {
        Assert.Throws<ArgumentException>(() => new Dispute(
            paymentId: 1,
            amount: new Money(1000, "TWD"),
            fee: new Money(450, "JPY"),
            evidenceDueBy: DateTimeOffset.UtcNow.AddDays(7)));
    }

    [Theory]
    [InlineData(DisputeStatus.Won)]
    [InlineData(DisputeStatus.Lost)]
    public void Pending可以轉到終態(DisputeStatus target)
    {
        var dispute = NewPending();
        Assert.True(dispute.TryTransitionTo(target));
        Assert.Equal(target, dispute.Status);
        Assert.NotNull(dispute.ResolvedAt);
    }

    [Fact]
    public void 終態不能再轉換()
    {
        var dispute = NewPending();
        dispute.TryTransitionTo(DisputeStatus.Lost);

        Assert.False(dispute.TryTransitionTo(DisputeStatus.Won));
    }
}
