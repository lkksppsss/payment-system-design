using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Reserves;

using Xunit;

namespace PaymentSystem.Tests.Domain.Reserves;

public class ReserveHoldTests
{
    [Fact]
    public void 建立時狀態一定是Held()
    {
        var hold = new ReserveHold(1, new Money(90, "TWD"), DateTimeOffset.UtcNow.AddDays(90));
        Assert.Equal(ReserveHoldStatus.Held, hold.Status);
    }

    [Fact]
    public void 還沒到ReleaseDate不能釋放()
    {
        var releaseDate = DateTimeOffset.UtcNow.AddDays(90);
        var hold = new ReserveHold(1, new Money(90, "TWD"), releaseDate);

        var result = hold.TryRelease(releaseDate.AddDays(-1));

        Assert.False(result);
        Assert.Equal(ReserveHoldStatus.Held, hold.Status);
    }

    [Fact]
    public void 到了ReleaseDate就能原子釋放_不需要中間態()
    {
        var releaseDate = DateTimeOffset.UtcNow.AddDays(90);
        var hold = new ReserveHold(1, new Money(90, "TWD"), releaseDate);

        var result = hold.TryRelease(releaseDate);

        Assert.True(result);
        Assert.Equal(ReserveHoldStatus.Released, hold.Status);
        Assert.NotNull(hold.ReleasedAt);
    }

    [Fact]
    public void 已經Released不能再釋放一次()
    {
        var releaseDate = DateTimeOffset.UtcNow.AddDays(90);
        var hold = new ReserveHold(1, new Money(90, "TWD"), releaseDate);
        hold.TryRelease(releaseDate);

        var result = hold.TryRelease(releaseDate.AddDays(1));

        Assert.False(result);
    }
}
