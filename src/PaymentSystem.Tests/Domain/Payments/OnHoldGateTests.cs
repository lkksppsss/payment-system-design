using PaymentSystem.Tests.TestKit;
using PaymentSystem.Domain.Payments;
using Xunit;

namespace PaymentSystem.Tests.Domain.Payments;

public class OnHoldGateTests
{
    // ---- Part A: SetOnHold 本身 ----

    // Authorized 狀態下開啟 hold 應該成功
    [Fact]
    public void SetOnHold_FromAuthorized_TurnOn_Succeeds()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        var result = payment.SetOnHold(true, "Test reason");
        Assert.True(result);
        Assert.True(payment.IsOnHold);
    }

    // Authorized 狀態下關閉 hold 應該成功
    [Fact]
    public void SetOnHold_FromAuthorized_TurnOff_Succeeds()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized);
        payment.SetOnHold(true, "Test reason"); // 先開啟 hold
        var result = payment.SetOnHold(false, ""); // 再關閉 hold
        Assert.True(result);
        Assert.False(payment.IsOnHold);
    }

    // Captured 狀態下開啟 hold 應該成功
    [Fact]
    public void SetOnHold_FromCaptured_TurnOn_Succeeds()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured);
        var result = payment.SetOnHold(true, "Test reason");
        Assert.True(result);
        Assert.True(payment.IsOnHold);
    }

    // Captured 狀態下關閉 hold 應該成功
    [Fact]
    public void SetOnHold_FromCaptured_TurnOff_Succeeds()
    {
        var payment = PaymentBuilder.InStatus(PaymentStatus.Captured);
        payment.SetOnHold(true, "Test reason"); // 先開啟 hold
        var result = payment.SetOnHold(false, ""); // 再關閉 hold
        Assert.True(result);
        Assert.False(payment.IsOnHold);
    }

    // ---- Part B: 閘門攔截（IsOnHold=true 時 TryTransitionTo 的行為）----

}
