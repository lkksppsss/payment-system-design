using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

using Xunit;

namespace PaymentSystem.Tests.Domain.Payments;

public class PaymentRefundTests
{
    [Fact]
    public void TryReserveRefund_只有Captured狀態才能退款()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);

        var result = payment.TryReserveRefund(new Money(100, PaymentBuilder.DefaultCurrency));

        Assert.False(result);
        Assert.Equal(0, payment.AmountRefunded.MinorUnit);
    }

    [Fact]
    public void TryReserveRefund_未超過原始金額時累加成功()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured); // Amount=1000

        Assert.True(payment.TryReserveRefund(new Money(600, PaymentBuilder.DefaultCurrency)));
        Assert.Equal(600, payment.AmountRefunded.MinorUnit);
    }

    [Fact]
    public void TryReserveRefund_加總超過原始金額時第二筆被拒絕()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured); // Amount=1000

        Assert.True(payment.TryReserveRefund(new Money(600, PaymentBuilder.DefaultCurrency)));
        var second = payment.TryReserveRefund(new Money(600, PaymentBuilder.DefaultCurrency)); // 600+600>1000

        Assert.False(second);
        Assert.Equal(600, payment.AmountRefunded.MinorUnit); // 被拒絕的那筆不能留下痕跡
    }

    [Fact]
    public void TryReserveRefund_剛好等於原始金額時通過()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured); // Amount=1000

        Assert.True(payment.TryReserveRefund(new Money(1000, PaymentBuilder.DefaultCurrency)));
        Assert.Equal(1000, payment.AmountRefunded.MinorUnit);
    }

    [Fact]
    public void ReleaseRefundReservation_Failed時歸還額度讓後續退款能重新申請()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured); // Amount=1000
        var amount = new Money(600, PaymentBuilder.DefaultCurrency);

        Assert.True(payment.TryReserveRefund(amount)); // Refund A 建立成 Pending，佔用600
        payment.ReleaseRefundReservation(amount);       // Refund A 轉 Failed，歸還額度
        Assert.Equal(0, payment.AmountRefunded.MinorUnit);

        Assert.True(payment.TryReserveRefund(new Money(1000, PaymentBuilder.DefaultCurrency))); // 額度已還，可以整筆退
    }

    [Fact]
    public void TryReserveRefund_幣別不符時拒絕()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured); // Currency=TWD

        var result = payment.TryReserveRefund(new Money(100, "JPY"));

        Assert.False(result);
    }

    [Fact]
    public void Reserve_RejectsOverflowWithoutMutation_AndAcceptsExactLimit()
    {
        var sut = PaymentBuilder.InStatus(PaymentStatus.Captured, new Money(long.MaxValue, "TWD"), Money.Zero("TWD"));
        Assert.True(sut.TryReserveRefund(new Money(1, "TWD")));
        Assert.False(sut.TryReserveRefund(new Money(long.MaxValue, "TWD")));
        Assert.Equal(1L, sut.AmountRefundedMinorUnit);
        Assert.True(sut.TryReserveRefund(new Money(long.MaxValue - 1, "TWD")));
        Assert.Equal(long.MaxValue, sut.AmountRefundedMinorUnit);
        Assert.False(sut.TryReserveRefund(new Money(1, "TWD")));
        Assert.Equal(long.MaxValue, sut.AmountRefundedMinorUnit);
    }

    [Theory]
    [InlineData(0L, "TWD")]
    [InlineData(-1L, "TWD")]
    [InlineData(2L, "TWD")]
    [InlineData(1L, "USD")]
    public void Release_InvalidAmountOrCurrency_PreservesReservation(long value, string currency)
    {
        var sut = PaymentBuilder.InStatus(PaymentStatus.Captured, new Money(long.MaxValue, "TWD"), Money.Zero("TWD"));
        Assert.True(sut.TryReserveRefund(new Money(1, "TWD")));
        Assert.Throws<InvalidOperationException>(() => sut.ReleaseRefundReservation(new Money(value, currency)));
        Assert.Equal(1L, sut.AmountRefundedMinorUnit);
        sut.ReleaseRefundReservation(new Money(1, "TWD"));
        Assert.Equal(0L, sut.AmountRefundedMinorUnit);
    }
}
