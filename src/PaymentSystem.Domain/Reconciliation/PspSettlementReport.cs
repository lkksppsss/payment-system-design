namespace PaymentSystem.Domain.Reconciliation;

/// <summary>
/// PSP 每日結算報表（design/06-reconciliation.md）。<see cref="DeclaredLineCount"/>／
/// <see cref="DeclaredTotalAmountMinorUnit"/> 是報表自己宣告的統計總結（trailer record，
/// 真實結算檔案常見的自我校驗欄位），用來在逐筆比對前先確認**這份報表本身沒有殘缺**——
/// 報表若只抓到一半，逐筆比對會把系統性事故偽裝成一批正常的 LocalOnly 時間差，見失敗模式表。
/// </summary>
public sealed record PspSettlementReport(
    int DeclaredLineCount,
    long DeclaredTotalAmountMinorUnit,
    string Currency,
    IReadOnlyList<PspSettlementLine> Lines);

/// <summary>報表上的一筆交易。Gross 金額——不含 PSP 自己那筆手續費的拆分（psp-processing-cost
/// 目前只開了科目，尚未接進記帳，見 design/06-reconciliation.md）。</summary>
public sealed record PspSettlementLine(string PspTransactionId, long AmountMinorUnit, string Currency);

/// <summary>主動查詢單筆交易即時狀態的結果（「你有對方沒有」用來排除報表延遲的機制）。</summary>
public sealed record PspTransactionQueryResult(string PspTransactionId, bool Captured, long AmountMinorUnit, string Currency);
