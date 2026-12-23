using MediatR;

namespace PaymentSystem.Api.Features.Commands.ResolveDispute;

/// <summary>
/// 卡組織判定結果（design/05-dispute-chargeback.md）。**這裡沒有真正的 webhook 端點
/// 也沒有排程對帳 job**——這是那兩者共同會做的事的手動觸發版本：不管結果是 webhook
/// 推來的還是排程主動查來的，最終效果都一樣（走同一個 handler）。
/// </summary>
public record ResolveDisputeCommand(Guid DisputePublicId, bool Won) : IRequest<ResolveDisputeResult>;

public record ResolveDisputeResult(bool Success, string? ErrorMessage);
