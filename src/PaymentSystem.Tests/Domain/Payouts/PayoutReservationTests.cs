using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payouts;

using Xunit;

namespace PaymentSystem.Tests.Domain.Payouts;

public class PayoutReservationTests
{
    [Fact]
    public void 可用餘額足夠時佔用成功且累加()
    {
        var reservation = PayoutReservation.CreateEmpty(1, "TWD");

        var ok = reservation.TryReserve(new Money(3000, "TWD"), new Money(5000, "TWD"));

        Assert.True(ok);
        Assert.Equal(3000, reservation.Reserved.MinorUnit);
    }

    [Fact]
    public void 加上既有佔用後超過可用餘額則拒絕()
    {
        var reservation = PayoutReservation.CreateEmpty(1, "TWD");
        reservation.TryReserve(new Money(4000, "TWD"), new Money(5000, "TWD"));

        var ok = reservation.TryReserve(new Money(2000, "TWD"), new Money(5000, "TWD")); // 4000+2000 > 5000

        Assert.False(ok);
        Assert.Equal(4000, reservation.Reserved.MinorUnit); // 沒被誤改
    }

    [Fact]
    public void 幣別不符時拒絕()
    {
        var reservation = PayoutReservation.CreateEmpty(1, "TWD");

        var ok = reservation.TryReserve(new Money(1000, "JPY"), new Money(5000, "TWD"));

        Assert.False(ok);
    }

    [Fact]
    public void 釋放後佔用額度減少()
    {
        var reservation = PayoutReservation.CreateEmpty(1, "TWD");
        reservation.TryReserve(new Money(3000, "TWD"), new Money(5000, "TWD"));

        reservation.Release(new Money(3000, "TWD"));

        Assert.Equal(0, reservation.Reserved.MinorUnit);
    }

    [Fact]
    public void Reserve_RejectsOverflowWithoutMutation_AndAcceptsExactLimit()
    {
        var sut = PayoutReservation.CreateEmpty(1, "TWD");
        Assert.True(sut.TryReserve(new Money(1, "TWD"), new Money(long.MaxValue, "TWD")));
        Assert.False(sut.TryReserve(new Money(long.MaxValue, "TWD"), new Money(long.MaxValue, "TWD")));
        Assert.False(sut.TryReserve(new Money(1, "TWD"), new Money(long.MinValue, "TWD")));
        Assert.Equal(1L, sut.ReservedAmountMinorUnit);
        Assert.True(sut.TryReserve(new Money(long.MaxValue - 1, "TWD"), new Money(long.MaxValue, "TWD")));
        Assert.Equal(long.MaxValue, sut.ReservedAmountMinorUnit);
        Assert.False(sut.TryReserve(new Money(1, "TWD"), new Money(long.MaxValue, "TWD")));
        Assert.Equal(long.MaxValue, sut.ReservedAmountMinorUnit);
    }

    [Theory]
    [InlineData(0L, "TWD")]
    [InlineData(-1L, "TWD")]
    [InlineData(2L, "TWD")]
    [InlineData(1L, "USD")]
    public void Release_InvalidAmountOrCurrency_PreservesReservation(long value, string currency)
    {
        var sut = PayoutReservation.CreateEmpty(1, "TWD");
        Assert.True(sut.TryReserve(new Money(1, "TWD"), new Money(long.MaxValue, "TWD")));
        Assert.Throws<InvalidOperationException>(() => sut.Release(new Money(value, currency)));
        Assert.Equal(1L, sut.ReservedAmountMinorUnit);
        sut.Release(new Money(1, "TWD"));
        Assert.Equal(0L, sut.ReservedAmountMinorUnit);
    }
}
