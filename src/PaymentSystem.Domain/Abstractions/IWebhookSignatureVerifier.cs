namespace PaymentSystem.Domain.Abstractions;

/// <summary>驗證 PSP webhook 簽章（design/02-payment-state-machine.md §3：PSP用私鑰簽、我方用公鑰驗）。</summary>
public interface IWebhookSignatureVerifier
{
    bool Verify(string rawBody, string? signature);
}
