namespace PaymentSystem.Domain.Ledger;

/// <summary>
/// 科目表（Chart of Accounts）：所有合法記帳科目的清單，
/// <see cref="LedgerEntry.AccountId"/> 外鍵指到這裡的 <see cref="Id"/>。
/// Id 是穩定不變的識別碼、Name 是可讀名稱，兩者分開是為了讓改名字不影響任何歷史分錄。
/// </summary>
public class ChartOfAccount
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public required AccountType AccountType { get; init; }
}
