using System.Text;

using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Webhooks;

/// <summary>IWebhookSignatureVerifier 的 RSA 實作，包住 PspSigningKeyProvider 這個具體類別
/// ——Handler 只依賴 Domain 的介面，跟這個系統其他 use case 同一個依賴方向規則。</summary>
public class RsaWebhookSignatureVerifier(PspSigningKeyProvider keyProvider) : IWebhookSignatureVerifier
{
    public bool Verify(string rawBody, string? signature) =>
        PspWebhookSignature.Verify(keyProvider.Rsa, Encoding.UTF8.GetBytes(rawBody), signature);
}
