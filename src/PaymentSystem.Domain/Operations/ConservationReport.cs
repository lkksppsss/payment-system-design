namespace PaymentSystem.Domain.Operations;

/// <summary>守恆檢查的三條等式（design/08-conservation-checks.md）。</summary>
public enum ConservationCheck
{
    /// <summary>等式 1：<c>Reserved(商家, 幣別)</c> ＝ 該商家該幣別 Pending 撥款請求的金額加總。</summary>
    ReservationVsPendingPayouts,

    /// <summary>等式 2：<c>Reserved</c> ≤ Ledger 的 <c>merchant-payable</c> 淨額，且 ≥ 0。</summary>
    ReservationWithinBalance,

    /// <summary>等式 3：各商家 <c>merchant-payable</c> 餘額加總 ＝ 該科目總額（沒有分錄漏填 MerchantId）。</summary>
    SubLedgerMatchesControlAccount,
}

/// <summary>
/// 一條不成立的等式。<paramref name="MerchantId"/> 為 null 表示無法歸屬到單一商家
/// （等式 3：只知道某幣別的科目總額跟商家加總對不上），這種不自動關閉任何商家，只告警。
/// </summary>
public sealed record ConservationFinding(ConservationCheck Check, long? MerchantId, string Currency, long Expected, long Actual)
{
    /// <summary>兩輪檢查比對「同一個問題」的鍵（金額可能因為並發寫入而不同，但同一條等式、同一個商家、同一個幣別仍是同一件事）。</summary>
    public (ConservationCheck, long?, string) Key => (Check, MerchantId, Currency);
}

/// <param name="ItemsChecked">檢查了幾個（商家，幣別）組合與幣別總額——每輪輸出，連續多輪為 0 本身就可疑。</param>
public sealed record ConservationReport(IReadOnlyList<ConservationFinding> Findings, int ItemsChecked);
