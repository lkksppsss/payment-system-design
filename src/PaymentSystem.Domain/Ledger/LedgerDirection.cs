namespace PaymentSystem.Domain.Ledger;

/// <summary>
/// 複式記帳的借貸方向。同一個 LedgerTransaction 底下所有 LedgerEntry
/// 依方向加總（Debit 記負、Credit 記正）必須等於零，這是原型要驗證的核心不變量。
/// </summary>
public enum LedgerDirection
{
    Debit,
    Credit,
}
