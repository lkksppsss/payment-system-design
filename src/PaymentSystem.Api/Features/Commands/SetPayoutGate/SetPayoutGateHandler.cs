using MediatR;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Api.Features.Commands.SetPayoutGate;

/// <summary>
/// 全域撥款開關的人工開關。**先寫稽核、再翻開關**：萬一中間失敗，「有稽核紀錄但開關沒變」比
/// 「開關變了卻沒有任何紀錄」安全得多（design/08-audit-trail.md：稽核要同生共死、不能漏）。
/// 只有維運操作者能操作，說明必填（<see cref="Actor"/> 已強制）。
/// </summary>
public class SetPayoutGateHandler(
    IPayoutGate gate,
    IPayoutGateHistoryRepository historyRepository,
    IActorContext actorContext,
    IClock clock,
    IUnitOfWork unitOfWork) : IRequestHandler<SetPayoutGateCommand, SetPayoutGateResult>
{
    public async Task<SetPayoutGateResult> Handle(SetPayoutGateCommand request, CancellationToken cancellationToken)
    {
        Actor actor = actorContext.Current;
        if (actor.Type != ActorType.Operator)
        {
            return new SetPayoutGateResult(false, "只有維運操作者能開關全域撥款", gate.Description);
        }

        if (gate.IsOpen == request.Open)
        {
            return new SetPayoutGateResult(false, $"撥款開關已經是{(request.Open ? "開啟" : "關閉")}狀態", gate.Description);
        }

        historyRepository.Add(new PayoutGateHistory(
            from: gate.IsOpen ? PayoutGateHistory.OpenState : PayoutGateHistory.ClosedState,
            to: request.Open ? PayoutGateHistory.OpenState : PayoutGateHistory.ClosedState,
            actor,
            request.Open ? AuditReasonCode.PayoutGateOpened : AuditReasonCode.PayoutGateClosed,
            note: null, // 建構子會取 actor.Note
            actorContext.CorrelationId,
            clock.UtcNow));
        await unitOfWork.SaveChangesAsync();

        if (request.Open)
        {
            gate.Open(actor.Note!);
        }
        else
        {
            gate.Close(actor.Note!);
        }

        return new SetPayoutGateResult(true, null, gate.Description);
    }
}
