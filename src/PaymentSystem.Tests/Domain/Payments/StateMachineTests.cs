using PaymentSystem.Tests.TestKit;
using PaymentSystem.Domain.Payments;
using Xunit;

namespace PaymentSystem.Tests.Domain.Payments;

public class StateMachineTests
{
    public static IEnumerable<object[]> LegalTransitions()
    {
        yield return new object[] { PaymentStatus.Created, PaymentStatus.Authorized } ;
        yield return new object[] { PaymentStatus.Created, PaymentStatus.Failed } ;
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Voided } ;
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Captured } ;
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Failed } ;
    }

    public static IEnumerable<object[]> IllegalTransitions()
    {
        yield return new object[] { PaymentStatus.Created, PaymentStatus.Captured };
        yield return new object[] { PaymentStatus.Created, PaymentStatus.Voided };
        yield return new object[] { PaymentStatus.Captured, PaymentStatus.Authorized };
        yield return new object[] { PaymentStatus.Captured, PaymentStatus.Voided };
        yield return new object[] { PaymentStatus.Captured, PaymentStatus.Failed };
        yield return new object[] { PaymentStatus.Voided, PaymentStatus.Authorized };
        yield return new object[] { PaymentStatus.Voided, PaymentStatus.Failed };
        yield return new object[] { PaymentStatus.Failed, PaymentStatus.Authorized };
        yield return new object[] { PaymentStatus.Failed, PaymentStatus.Captured };
        yield return new object[] { PaymentStatus.Failed, PaymentStatus.Voided };
    }
    // OnHold 中該被擋住的轉換：mermaid 圖上 OnHold 沒有直接 --> Voided/Captured 這兩條出邊；
    // (Captured, Fail) 也擋在這裡——2026-08-25 決策：Captured＝已付款，審查沒過不能直接變 Fail
    // （Fail＝從沒成功過，Captured 之後是「成功過又被抵銷」，退款是另一條路，unit 5 才設計），

    public static IEnumerable<object[]> IllegalTransitionsOnHold()
    {
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Voided };
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Captured };
        yield return new object[] { PaymentStatus.Captured, PaymentStatus.Failed };
    }

    // OnHold 中該放行的轉換：mermaid 圖上 OnHold --> Fail（審查沒過、走終止），
    // 但只適用來源是 Authorized（錢還沒真的動）；來源是 Captured 的情況見上面 IllegalTransitionsOnHold 的註解
    public static IEnumerable<object[]> LegalTransitionsOnHold()
    {
        yield return new object[] { PaymentStatus.Authorized, PaymentStatus.Failed };
    }

    [Theory]
    [MemberData(nameof(LegalTransitions))]
    public void LegalTransition(PaymentStatus from, PaymentStatus to)
    {
        var payment = PaymentBuilder.InStatus(from);
        var result = payment.TryTransitionTo(to);
        Assert.True(result);
    }

    [Theory]
    [MemberData(nameof(IllegalTransitions))]
    public void IllegalTransition(PaymentStatus from, PaymentStatus to)
    {
        var payment = PaymentBuilder.InStatus(from);
        var result = payment.TryTransitionTo(to);
        Assert.False(result);
    }


    [Theory]
    [MemberData(nameof(IllegalTransitionsOnHold))]
    public void IllegalTransitionOnHold(PaymentStatus from, PaymentStatus to)
    {
        var payment = PaymentBuilder.InStatus(from);
        payment.SetOnHold(true, "Test reason");
        var result = payment.TryTransitionTo(to);
        Assert.False(result);
    }

    [Theory]
    [MemberData(nameof(LegalTransitionsOnHold))]
    public void LegalTransitionOnHold(PaymentStatus from, PaymentStatus to)
    {
        var payment = PaymentBuilder.InStatus(from);
        payment.SetOnHold(true, "Test reason");
        var result = payment.TryTransitionTo(to);
        Assert.True(result);
    }
}
