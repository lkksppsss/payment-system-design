using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IWebhookSignatureVerifier 的測試道具——驗簽邏輯本身的正確性由 PspWebhookSignatureTests
/// （真的用 RSA 簽/驗）驗證，這裡只是讓 Handler 測試能控制「簽章有效/無效」這個前提條件。</summary>
public class FakeWebhookSignatureVerifier : IWebhookSignatureVerifier
{
    public bool ShouldVerify { get; set; } = true;

    public bool Verify(string rawBody, string? signature) => ShouldVerify;
}
