using MediatR;

namespace PaymentSystem.Api.Features.Commands.RunReconciliation;

public record RunReconciliationCommand(DateOnly BatchDate) : IRequest<RunReconciliationResult>;

public record RunReconciliationResult(
    bool Success,
    string? FailureReason,
    int MatchedCount,
    int LocalOnlyCount,
    int RemoteOnlyCount,
    int AmountMismatchCount,
    int BucketsProcessed = 0,
    int BucketsSkipped = 0);
