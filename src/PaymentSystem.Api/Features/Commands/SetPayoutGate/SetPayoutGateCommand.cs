using MediatR;

namespace PaymentSystem.Api.Features.Commands.SetPayoutGate;

/// <summary>開啟或關閉全域撥款開關（design/08-launch-fear-list.md §7）。<c>Open</c> 一律由維運明確執行。</summary>
public record SetPayoutGateCommand(bool Open) : IRequest<SetPayoutGateResult>;

public record SetPayoutGateResult(bool Success, string? ErrorMessage, string State);
