using PaymentSystem.Domain.Common;

namespace PaymentSystem.Tests.Domain.Common;

/// <summary>
/// Money 存在的唯一理由就是讓跨幣別運算爆炸。這些測試就是在驗證它真的會炸。
/// </summary>
public class MoneyTests
{
    [Fact]
    public void Add_SameCurrency_Sums()
    {
        var result = new Money(100, "TWD") + new Money(30, "TWD");

        Assert.Equal(new Money(130, "TWD"), result);
    }

    [Fact]
    public void Add_DifferentCurrency_Throws()
    {
        var twd = new Money(100, "TWD");
        var jpy = new Money(100, "JPY");

        Assert.Throws<InvalidOperationException>(() => twd + jpy);
    }

    [Fact]
    public void Subtract_DifferentCurrency_Throws()
    {
        var twd = new Money(100, "TWD");
        var usd = new Money(100, "USD");

        Assert.Throws<InvalidOperationException>(() => twd - usd);
    }
}
