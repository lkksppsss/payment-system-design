using MediatR;

namespace PaymentSystem.Api.Features.Commands.DeliverOutbox;

/// <summary>搬運一批到了重送時間的 Outbox 事件給商家。無參數。</summary>
public record DeliverOutboxCommand : IRequest<DeliverOutboxResult>;

/// <param name="Due">本輪撈到幾筆到時間的事件。</param>
/// <param name="Delivered">成功送達。</param>
/// <param name="Retrying">失敗但已排下次重送。</param>
/// <param name="Dead">本輪新放棄（進死信）。</param>
/// <param name="Skipped">被別的搬運程序先處理了（樂觀並發衝突），略過。</param>
public record DeliverOutboxResult(int Due, int Delivered, int Retrying, int Dead, int Skipped);
