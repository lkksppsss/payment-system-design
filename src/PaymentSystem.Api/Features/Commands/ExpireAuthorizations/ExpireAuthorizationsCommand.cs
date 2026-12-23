using MediatR;

namespace PaymentSystem.Api.Features.Commands.ExpireAuthorizations;

/// <summary>
/// 過期授權自動釋放（2026-09-18，補 `Voided` 零呼叫路徑缺口的第二半）。無參數——每次執行都用
/// 「現在」往回抓固定天數，跟 <c>RunReconciliationCommand</c> 需要指定 <c>BatchDate</c> 不同：
/// 對帳是「處理某一天的批次」，這裡是「處理所有已經過期的候選」，沒有批次日的概念。
/// </summary>
public record ExpireAuthorizationsCommand : IRequest<ExpireAuthorizationsResult>;

/// <summary>
/// <paramref name="SkippedCount"/>：重讀後狀態已被別條路徑改走（例如 capture 搶贏），或樂觀並發衝突重試用盡的筆。
/// 2026-10-21 起凍結中（`IsOnHold`）的過期授權也會被取消，不再算跳過，見 ExpireAuthorizationsHandler。
/// </summary>
public record ExpireAuthorizationsResult(int VoidedCount, int SkippedCount);
