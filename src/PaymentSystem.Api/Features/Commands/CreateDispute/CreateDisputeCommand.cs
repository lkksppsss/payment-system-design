using MediatR;

namespace PaymentSystem.Api.Features.Commands.CreateDispute;

/// <summary>
/// 卡組織通知一筆 chargeback（design/05-dispute-chargeback.md）。**這裡沒有真正的
/// webhook 端點**——目前系統沒有接真實卡組織，這是那個未來 webhook 會做的事的
/// 手動觸發版本，跟 CompleteRefundCommand 同一個理由。
/// </summary>
public record CreateDisputeCommand(
    Guid PaymentPublicId,
    long AmountMinorUnit,
    long FeeAmountMinorUnit,
    string Currency,
    DateTimeOffset EvidenceDueBy) : IRequest<CreateDisputeResult>;

/// <summary>`DisputeId` 是對外的 <c>Dispute.PublicId</c>。</summary>
public record CreateDisputeResult(bool Success, Guid? DisputeId, string? ErrorMessage);
