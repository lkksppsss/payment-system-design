namespace PaymentSystem.Domain.Common;

/// <summary>
/// 金額 ＋ 幣別的值物件（ADR-001 的型別層落實）。
///
/// 存在理由：重整前 <c>AmountMinorUnit</c>(long) 與 <c>Currency</c>(string) 是兩個各自獨立的
/// 裸欄位，程式任何一處都能把 TWD 的數字加到 JPY 上而不會有人喊停。把兩者綁成一個型別後，
/// **跨幣別運算在編譯不出錯、但執行時一定爆炸**——寧可炸在測試，不要炸在對帳。
///
/// 刻意不做的事：**不提供匯率轉換**。換匯是一筆有牌價、有時間點、有損益科目的「交易」，
/// 不是一個算術運算；把它塞進 Money 會讓「金額」與「換匯決策」混在一起（見單元 9b）。
/// </summary>
public readonly record struct Money(long MinorUnit, string Currency)
{
    public static Money Zero(string currency) => new(0, currency);

    public bool IsZero => MinorUnit == 0;
    public bool IsPositive => MinorUnit > 0;

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left with { MinorUnit = checked(left.MinorUnit + right.MinorUnit) };
    }

    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return left with { MinorUnit = checked(left.MinorUnit - right.MinorUnit) };
    }

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (!string.Equals(left.Currency, right.Currency, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"不能直接對不同幣別做運算：{left.Currency} 與 {right.Currency}。" +
                "跨幣別要走換匯，換匯是一筆有牌價與損益科目的交易，不是加減法。");
        }
    }

    public override string ToString() => $"{MinorUnit} {Currency}";
}
