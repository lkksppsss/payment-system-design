using MediatR;

namespace PaymentSystem.Api.Features.Commands.ProcessPspWebhook;

/// <summary><paramref name="RawBody"/> 是驗簽用的原始位元組來源——反序列化後的物件重新序列化
/// 不保證跟原始 bytes 一致（欄位順序／空白／編碼都可能不同），驗簽一定要用原始字串。</summary>
public record ProcessPspWebhookCommand(string RawBody, string? Signature, PspWebhookEvent? ParsedEvent) : IRequest<ProcessPspWebhookResult>;

public record ProcessPspWebhookResult(bool Success, int StatusCode, string? Message);
