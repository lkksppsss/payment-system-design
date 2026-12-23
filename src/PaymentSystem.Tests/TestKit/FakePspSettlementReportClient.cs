using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Reconciliation;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IPspSettlementReportClient 的測試道具——沒有真實 PSP 可打，測試自己塞報表與查詢結果。</summary>
public class FakePspSettlementReportClient : IPspSettlementReportClient
{
    private readonly Dictionary<DateOnly, PspSettlementReport> _reports = new();
    private readonly Dictionary<string, PspTransactionQueryResult?> _queryResults = new();

    public void SetReport(DateOnly date, PspSettlementReport report) => _reports[date] = report;

    public void SetQueryResult(string pspTransactionId, PspTransactionQueryResult? result) => _queryResults[pspTransactionId] = result;

    public Task<PspSettlementReport> FetchDailyReportAsync(DateOnly reportDate, CancellationToken cancellationToken) =>
        Task.FromResult(_reports.TryGetValue(reportDate, out var report) ? report : new PspSettlementReport(0, 0, "TWD", []));

    public Task<PspTransactionQueryResult?> QueryTransactionAsync(string pspTransactionId, CancellationToken cancellationToken) =>
        Task.FromResult(_queryResults.TryGetValue(pspTransactionId, out var result) ? result : null);
}
