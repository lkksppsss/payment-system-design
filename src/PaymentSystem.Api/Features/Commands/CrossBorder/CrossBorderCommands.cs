using System.Text.Json.Serialization;

using MediatR;

using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Api.Features.Commands.CrossBorder;

/// <summary>所有跨境出款命令共用的回應（design/09-cross-border-payout-diff.md）。</summary>
public record CrossBorderResult(bool Success, string? Status, string? ErrorMessage, Guid? TransferPublicId = null)
{
    public static CrossBorderResult Ok(CrossBorderTransfer t) => new(true, t.Status.ToString(), null, t.PublicId);

    public static CrossBorderResult Fail(string message, CrossBorderTransfer? t = null) =>
        new(false, t?.Status.ToString(), message, t?.PublicId);
}

/// <summary>建立報價。固定收到時 <c>AmountMinorUnit</c> 是收款方要收到的目標幣別金額；固定付出時是付款方要付的來源幣別金額。</summary>
public record CreateCrossBorderTransferCommand(
    TransferMode Mode, long AmountMinorUnit, string SourceCurrency, string TargetCurrency,
    int QuoteValidityMinutes, long ToleranceMinorUnit, long MerchantId, string IdempotencyKey) : IRequest<CrossBorderResult>;

/// <summary>銀行入帳通知（銀行事實，無法拒收）。以送銀行的參考編號匹配原單。</summary>
public record ReceiveCrossBorderFundsCommand(string BankReference, long AmountMinorUnit, string Currency) : IRequest<CrossBorderResult>;

/// <summary>篩查後指示轉出。</summary>
public record DispatchCrossBorderTransferCommand(Guid TransferPublicId) : IRequest<CrossBorderResult>;

/// <summary>送出 timeout 後的處置：先查詢，不重送。</summary>
public record ResolveUnknownTransferCommand(Guid TransferPublicId) : IRequest<CrossBorderResult>;

/// <summary>銀行回報：供應商確認收到（階段③）。</summary>
public record ConfirmCrossBorderDeliveryCommand(Guid TransferPublicId) : IRequest<CrossBorderResult>;

/// <summary>銀行回報：退匯。只反轉階段②。</summary>
public record ReturnCrossBorderTransferCommand(Guid TransferPublicId, BankReturnReason Reason, long ReturnFeeTargetMinorUnit = 0) : IRequest<CrossBorderResult>;

public record RequestCrossBorderRefundCommand(Guid TransferPublicId) : IRequest<CrossBorderResult>;

public record CompleteCrossBorderRefundCommand(Guid TransferPublicId) : IRequest<CrossBorderResult>;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComplianceDecision
{
    Release,
    Refund,
}

/// <summary>法遵對 ComplianceHold 的裁決。系統不得自動退。</summary>
public record ResolveComplianceHoldCommand(Guid TransferPublicId, ComplianceDecision Decision) : IRequest<CrossBorderResult>;
