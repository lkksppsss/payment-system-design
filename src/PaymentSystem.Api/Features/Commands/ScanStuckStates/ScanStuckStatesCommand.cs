using MediatR;

using PaymentSystem.Domain.Operations;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Api.Features.Commands.ScanStuckStates;

/// <summary>卡住狀態掃描（design/08-stuck-detection-and-outbox-giveup.md）。無參數。</summary>
public record ScanStuckStatesCommand : IRequest<ScanStuckStatesResult>;

/// <param name="StaleIdempotencyRemoved">處理中太久而被視為死亡、已刪除讓重送可重做的冪等紀錄數（自癒）。</param>
/// <param name="Counts">其餘「沒有自動處置、只能告警或催人」的現況。</param>
/// <param name="Outbox">Outbox 的整體指標：最老待送事件的存活時間、重送中筆數、死信深度（看速率與分布，不對單筆告警）。</param>
public record ScanStuckStatesResult(int StaleIdempotencyRemoved, StuckStateCounts Counts, OutboxStats Outbox)
{
    /// <summary>本輪掃描檢視了幾筆（含沒卡住的）——每輪輸出，連續為 0 本身可疑。</summary>
    public int Scanned => Counts.PendingRefundsTotal + Counts.PendingPayoutsTotal + Counts.OpenDiscrepanciesTotal + StaleIdempotencyRemoved + Outbox.PendingTotal + Outbox.DeadTotal;

    /// <summary>真的卡住的筆數。</summary>
    public int Found => StaleIdempotencyRemoved + Counts.PendingRefundsStuck + Counts.PendingPayoutsStuck + Counts.OpenDiscrepanciesOver24Hours + Outbox.DeadTotal;
}
