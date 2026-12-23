using MediatR;

namespace PaymentSystem.Api.Features.Commands.ReplayOutbox;

/// <summary>
/// 維運重放死信事件（design/08：重放是預設的補救路徑）。指定單一事件（<paramref name="EventId"/>）
/// 或某商家的全部死信（<paramref name="MerchantPublicId"/>），兩者擇一。
/// </summary>
public record ReplayOutboxCommand(Guid? EventId, Guid? MerchantPublicId) : IRequest<ReplayOutboxResult>;

public record ReplayOutboxResult(bool Success, int Replayed, string? ErrorMessage);
