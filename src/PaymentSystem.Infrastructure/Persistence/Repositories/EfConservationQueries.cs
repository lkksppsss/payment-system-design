using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// 守恆檢查的 EF 實作（design/08-conservation-checks.md）。三個聚合查詢各掃一次，比對在記憶體裡做。
/// **每次都是整張 Ledger 的當下加總**——現在的量級沒問題；量大時這支查詢會是第一個變重的，
/// 解法就是 design/07-id-strategy-and-single-node.md「不做清單」的餘額快照，屆時檢查改成對快照加增量。
/// </summary>
public class EfConservationQueries(PaymentSystemDbContext db) : IConservationQueries
{
    private const string MerchantPayable = "merchant-payable";

    public async Task<ConservationReport> RunAsync()
    {
        var findings = new List<ConservationFinding>();

        var reserved = await db.PayoutReservations.AsNoTracking()
            .Select(r => new { r.MerchantId, r.Currency, Amount = r.ReservedAmountMinorUnit })
            .ToListAsync();

        var pendingSums = await db.PayoutRequests.AsNoTracking()
            .Where(p => p.Status == PayoutStatus.Pending)
            .GroupBy(p => new { p.MerchantId, p.Currency })
            .Select(g => new { g.Key.MerchantId, g.Key.Currency, Amount = g.Sum(p => p.AmountMinorUnit) })
            .ToListAsync();

        var payableNet = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.AccountId == MerchantPayable && e.MerchantId != null)
            .GroupBy(e => new { MerchantId = e.MerchantId!.Value, e.Currency })
            .Select(g => new
            {
                g.Key.MerchantId,
                g.Key.Currency,
                Net = g.Sum(e => e.Direction == LedgerDirection.Credit ? e.AmountMinorUnit : -e.AmountMinorUnit),
            })
            .ToListAsync();

        var controlTotals = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.AccountId == MerchantPayable)
            .GroupBy(e => e.Currency)
            .Select(g => new
            {
                Currency = g.Key,
                Total = g.Sum(e => e.Direction == LedgerDirection.Credit ? e.AmountMinorUnit : -e.AmountMinorUnit),
            })
            .ToListAsync();

        Dictionary<(long, string), long> reservedByKey = reserved.ToDictionary(r => (r.MerchantId, r.Currency), r => r.Amount);
        Dictionary<(long, string), long> pendingByKey = pendingSums.ToDictionary(p => (p.MerchantId, p.Currency), p => p.Amount);
        Dictionary<(long, string), long> netByKey = payableNet.ToDictionary(p => (p.MerchantId, p.Currency), p => p.Net);

        // 等式 1：Reserved ＝ Pending 撥款請求加總（兩邊任何一邊沒有紀錄都當 0）。
        // 等式 2：0 ≤ Reserved ≤ merchant-payable 淨額。
        var keys = reservedByKey.Keys.Union(pendingByKey.Keys).ToList();
        foreach ((long merchantId, string currency) in keys)
        {
            long reservedAmount = reservedByKey.GetValueOrDefault((merchantId, currency));
            long pendingAmount = pendingByKey.GetValueOrDefault((merchantId, currency));
            long net = netByKey.GetValueOrDefault((merchantId, currency));

            if (reservedAmount != pendingAmount)
            {
                findings.Add(new ConservationFinding(
                    ConservationCheck.ReservationVsPendingPayouts, merchantId, currency, pendingAmount, reservedAmount));
            }

            if (reservedAmount < 0 || reservedAmount > net)
            {
                findings.Add(new ConservationFinding(
                    ConservationCheck.ReservationWithinBalance, merchantId, currency, net, reservedAmount));
            }
        }

        // 等式 3：各商家 merchant-payable 餘額加總 ＝ 科目總額——差額就是「沒帶 MerchantId 的分錄」，
        // 這種分錄無法歸屬到單一商家，所以 MerchantId 為 null、只告警不自動關閉。
        foreach (var control in controlTotals)
        {
            long attributed = payableNet.Where(p => p.Currency == control.Currency).Sum(p => p.Net);
            if (attributed != control.Total)
            {
                findings.Add(new ConservationFinding(
                    ConservationCheck.SubLedgerMatchesControlAccount, null, control.Currency, control.Total, attributed));
            }
        }

        return new ConservationReport(findings, keys.Count + controlTotals.Count);
    }
}
