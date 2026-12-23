namespace PaymentSystem.Domain.Ledger;

/// <summary>
/// 複式記帳科目的分類。決定這個科目是「過路財」還是「留底財」：
/// Asset/Liability 遲早會歸零（資產轉存款、負債被付掉）；Income 會一直累加，不會被付掉。
/// </summary>
public enum AccountType
{
    Asset,
    Liability,
    Equity,
    Income,
    Expense,
}
