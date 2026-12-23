using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Outbox;

namespace PaymentSystem.Infrastructure.Outbox;

/// <summary>
/// 佔位用的商家端點回應設定（比照 <c>ReconciliationReportOverrideStore</c> 的先例）。
/// **只供開發與端到端驗證**：沒有真實商家端點可接，這裡讓驗證能模擬「商家端點壞掉／恢復」。
/// <c>StatusCode</c> 為 0 代表連線失敗（沒有 HTTP 回應）。
/// </summary>
public sealed class MerchantWebhookStubSettings
{
    private int _statusCode = 200;

    public int StatusCode
    {
        get => Volatile.Read(ref _statusCode);
        set => Volatile.Write(ref _statusCode, value);
    }
}

/// <summary>
/// 佔位版的 <see cref="IMerchantWebhookClient"/>：不真的呼叫任何網路，依 <see cref="MerchantWebhookStubSettings"/> 回傳結果。
/// 真實版需要 <c>Merchant</c> 有端點網址與簽章金鑰（目前模型沒有）、逾時設定、以及送出時帶上穩定的 event ID。
/// </summary>
public sealed class StubMerchantWebhookClient(MerchantWebhookStubSettings settings) : IMerchantWebhookClient
{
    public Task<WebhookDeliveryResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        int status = settings.StatusCode;

        return Task.FromResult(status switch
        {
            0 => WebhookDeliveryResult.Failed(null, "連線失敗（模擬）"),
            >= 200 and < 300 => WebhookDeliveryResult.Ok(status),
            _ => WebhookDeliveryResult.Failed(status, $"商家端點回 {status}（模擬）"),
        });
    }
}
