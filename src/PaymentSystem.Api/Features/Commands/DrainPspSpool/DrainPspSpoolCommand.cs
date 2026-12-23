using MediatR;

namespace PaymentSystem.Api.Features.Commands.DrainPspSpool;

/// <summary>把 PSP 結果暫存區裡「沒寫進資料庫」的授權補寫回去。無參數。</summary>
public record DrainPspSpoolCommand : IRequest<DrainPspSpoolResult>;

/// <param name="Total">暫存區目前的筆數（處理前）。</param>
/// <param name="Recovered">本輪補寫回資料庫的筆數。</param>
/// <param name="AlreadyRecorded">資料庫其實已經有這筆（原請求或商家重送寫成功了），只是清掉暫存。</param>
/// <param name="Skipped">這一輪不處理：太新（原請求可能還在跑）、原請求的冪等紀錄仍在處理中、或補寫時撞到並發。</param>
/// <param name="Stuck">需要人工處理：商家不存在、冪等 key 已被用在不同內容的請求、冪等紀錄與資料庫不一致。</param>
/// <param name="OldestAgeSeconds">暫存區最老一筆的存活時間（處理前）——「暫存區深度為 0 且最老存活為 0」是停機補記的前提之一。</param>
public record DrainPspSpoolResult(int Total, int Recovered, int AlreadyRecorded, int Skipped, int Stuck, long OldestAgeSeconds);
