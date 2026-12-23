using MediatR;

namespace PaymentSystem.Api.Features.Commands.RunConservationCheck;

/// <summary>守恆檢查（design/08-conservation-checks.md）。無參數——每次都檢查整個系統當下的加總。</summary>
public record RunConservationCheckCommand : IRequest<RunConservationCheckResult>;

/// <param name="ItemsChecked">本輪檢查了幾個（商家，幣別）組合與幣別總額。</param>
/// <param name="ConfirmedFindings">兩輪檢查都不成立的等式數（排除並發寫入造成的短暫不等）。</param>
/// <param name="MerchantsBlocked">本次新關閉撥款的商家數。</param>
/// <param name="CircuitBroken">同一輪受影響商家超過上限，不自動關閉任何商家，改最高級告警。</param>
/// <param name="UnattributedFindings">無法歸屬到單一商家的不成立等式（等式 3），只告警。</param>
public record RunConservationCheckResult(
    int ItemsChecked,
    int ConfirmedFindings,
    int MerchantsBlocked,
    bool CircuitBroken,
    int UnattributedFindings);
