namespace PaymentSystem.Api.Features.Commands.ProcessPspWebhook;

/// <summary>
/// 通用 PSP webhook 事件信封（design/02-payment-state-machine.md §3）。
/// 目前只接了 <c>payment.aml_frozen</c>／<c>payment.aml_cleared</c> 兩種 <see cref="EventType"/>
/// —— AML 事後凍結情境（design/01-funds-flow.md），先前完全沒有任何呼叫路徑。
/// <see cref="PaymentId"/> 是 <c>Payment.PublicId</c>（對外識別）——webhook 契約不出現內部 bigint Id。
/// </summary>
public record PspWebhookEvent(string EventId, string EventType, Guid PaymentId, string? Reason);
