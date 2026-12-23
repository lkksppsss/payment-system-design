using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Domain.CrossBorder;

/// <summary>
/// 跨境出款各階段的分錄（design/09-cross-border-payout-diff.md §9c）。
/// 每個階段一筆 <see cref="LedgerTransaction"/>，各自 per-currency 平衡。
///
/// 階段③ 的設計表只寫「借客戶資金負債／貸在途款項」，但負債是來源幣別、在途款項是目標幣別，
/// 照寫會在兩個幣別各自不平。所以換匯那一步要走一對 `fx-position`（ADR-010）：
/// 來源幣別腿借負債、貸 fx-position；目標幣別腿借 fx-position、貸在途款項。
/// 兩個幣別各自接平，fx-position 在兩個幣別的殘留餘額就是平台的匯兌損益。
/// </summary>
public static class CrossBorderLedger
{
    public const string SourceType = "CrossBorderTransfer";
    public const string Bank = "bank-account";
    public const string CustomerFundsLiability = "customer-funds-liability";
    public const string FundsInTransit = "funds-in-transit";
    public const string FxPosition = "fx-position";
    public const string BankReturnFeeExpense = "bank-return-fee-expense";

    /// <summary>入帳（階段①，也用於補款與退款後才到的補款）：借銀行／貸客戶資金負債。</summary>
    public static LedgerTransaction FundsReceived(CrossBorderTransfer transfer, Money received, DateTimeOffset? at = null) =>
        LedgerTransaction.Create(SourceType, transfer.Id, new[]
        {
            LedgerEntry.Debit(Bank, received),
            LedgerEntry.Credit(CustomerFundsLiability, received),
        }, at);

    /// <summary>階段②指示轉出：借在途款項／貸銀行（目標幣別，海外預置帳戶）。</summary>
    public static LedgerTransaction Dispatched(CrossBorderTransfer transfer, DateTimeOffset? at = null) =>
        LedgerTransaction.Create(SourceType, transfer.Id, new[]
        {
            LedgerEntry.Debit(FundsInTransit, transfer.Target),
            LedgerEntry.Credit(Bank, transfer.Target),
        }, at);

    /// <summary>階段③供應商確認收到：履行負債（見類別註解的 fx-position 說明）。</summary>
    public static LedgerTransaction Delivered(CrossBorderTransfer transfer, DateTimeOffset? at = null) =>
        LedgerTransaction.Create(SourceType, transfer.Id, new[]
        {
            LedgerEntry.Debit(CustomerFundsLiability, transfer.NetCustomerFunds),
            LedgerEntry.Credit(FxPosition, transfer.NetCustomerFunds),
            LedgerEntry.Debit(FxPosition, transfer.Target),
            LedgerEntry.Credit(FundsInTransit, transfer.Target),
        }, at);

    /// <summary>退匯：**只反轉階段②**。客戶資金負債不動、階段③ 從未發生。</summary>
    public static LedgerTransaction ReturnedFromBank(CrossBorderTransfer transfer, DateTimeOffset? at = null) =>
        LedgerTransaction.Create(SourceType, transfer.Id, new[]
        {
            LedgerEntry.Debit(Bank, transfer.Target),
            LedgerEntry.Credit(FundsInTransit, transfer.Target),
        }, at);

    /// <summary>
    /// 退匯手續費（銀行從退回的款項裡扣的，目標幣別）。**平台先墊**：借退匯手續費用／貸銀行。
    /// 歸客戶承擔時再收回：來源幣別腿借客戶資金負債／貸 fx-position，目標幣別腿借 fx-position／貸退匯手續費用
    /// （把剛才的費用沖掉），兩個幣別各自平衡，費用淨額為 0。手續費為 0 時回傳 null，不記帳。
    /// </summary>
    public static LedgerTransaction? ReturnFee(CrossBorderTransfer transfer, DateTimeOffset? at = null)
    {
        if (transfer.LastReturnFeeTargetMinorUnit <= 0)
        {
            return null;
        }

        var fee = new Money(transfer.LastReturnFeeTargetMinorUnit, transfer.TargetCurrency);
        var entries = new List<LedgerEntry>
        {
            LedgerEntry.Debit(BankReturnFeeExpense, fee),
            LedgerEntry.Credit(Bank, fee),
        };

        if (transfer.LastReturnFeeChargedSourceMinorUnit > 0)
        {
            var charged = new Money(transfer.LastReturnFeeChargedSourceMinorUnit, transfer.SourceCurrency);
            entries.Add(LedgerEntry.Debit(CustomerFundsLiability, charged));
            entries.Add(LedgerEntry.Credit(FxPosition, charged));
            entries.Add(LedgerEntry.Debit(FxPosition, fee));
            entries.Add(LedgerEntry.Credit(BankReturnFeeExpense, fee));
        }

        return LedgerTransaction.Create(SourceType, transfer.Id, entries, at);
    }

    /// <summary>退款完成：借客戶資金負債／貸銀行（來源幣別，原付款全額；尚未換匯所以沒有匯損）。</summary>
    public static LedgerTransaction Refunded(CrossBorderTransfer transfer, Money amount, DateTimeOffset? at = null) =>
        LedgerTransaction.Create(SourceType, transfer.Id, new[]
        {
            LedgerEntry.Debit(CustomerFundsLiability, amount),
            LedgerEntry.Credit(Bank, amount),
        }, at);
}
