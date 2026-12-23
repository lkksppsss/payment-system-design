using System.Security.Cryptography;
using System.Text;

using PaymentSystem.Infrastructure.Webhooks;

namespace PaymentSystem.Tests.Infrastructure;

/// <summary>驗證 RSA 簽章/驗證本身真的對稱——公鑰驗得過私鑰簽的東西，驗不過偽造的東西。
/// Handler 層的測試（ProcessPspWebhookHandlerTests）只用 Fake 驗證器，真正的加密邏輯靠這裡把關。</summary>
public class PspWebhookSignatureTests
{
    [Fact]
    public void 用私鑰簽的東西公鑰驗得過()
    {
        using var rsa = RSA.Create(2048);
        byte[] payload = Encoding.UTF8.GetBytes("""{"eventId":"evt-1","eventType":"payment.aml_frozen"}""");

        string signature = PspWebhookSignature.Sign(rsa, payload);

        Assert.True(PspWebhookSignature.Verify(rsa, payload, signature));
    }

    [Fact]
    public void 內容被竄改後驗證失敗()
    {
        using var rsa = RSA.Create(2048);
        byte[] original = Encoding.UTF8.GetBytes("""{"amount":1000}""");
        byte[] tampered = Encoding.UTF8.GetBytes("""{"amount":9999}""");

        string signature = PspWebhookSignature.Sign(rsa, original);

        Assert.False(PspWebhookSignature.Verify(rsa, tampered, signature));
    }

    [Fact]
    public void 用別把金鑰簽的東西驗證失敗()
    {
        using var signerKey = RSA.Create(2048);
        using var verifierKey = RSA.Create(2048); // 不同金鑰對，模擬冒充的發送方
        byte[] payload = Encoding.UTF8.GetBytes("""{"eventId":"evt-1"}""");

        string signature = PspWebhookSignature.Sign(signerKey, payload);

        Assert.False(PspWebhookSignature.Verify(verifierKey, payload, signature));
    }

    [Fact]
    public void 簽章不是合法base64時驗證失敗而非丟例外()
    {
        using var rsa = RSA.Create(2048);
        byte[] payload = Encoding.UTF8.GetBytes("payload");

        Assert.False(PspWebhookSignature.Verify(rsa, payload, "not-valid-base64!!!"));
    }
}
