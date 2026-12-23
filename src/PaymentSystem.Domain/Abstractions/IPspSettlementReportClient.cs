using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// 對 PSP 的**出站**呼叫（——這系統之前只接 PSP 的 webhook，從沒主動打電話問過它）。
/// 跟 <c>IPaymentRepository</c> 這類介面不同：另一邊是真實的外部黑盒，這系統從起
/// 就只決定契約、不碰內部（design/06-reconciliation.md）。正式實作留給日後真的接上 PSP 時再寫，
/// 目前只有 Infrastructure 的 Stub 版本。
/// </summary>
public interface IPspSettlementReportClient
{
    /// <summary>抓某一天的結算報表。</summary>
    Task<PspSettlementReport> FetchDailyReportAsync(DateOnly reportDate, CancellationToken cancellationToken);

    /// <summary>主動查詢單筆交易目前的即時狀態——「你有對方沒有」用來排除報表延遲的機制，
    /// 跟報表是兩個不同的 PSP API。</summary>
    Task<PspTransactionQueryResult?> QueryTransactionAsync(string pspTransactionId, CancellationToken cancellationToken);
}
