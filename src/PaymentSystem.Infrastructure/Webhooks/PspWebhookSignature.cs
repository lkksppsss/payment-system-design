using System.Security.Cryptography;

namespace PaymentSystem.Infrastructure.Webhooks;

/// <summary>RSA 簽章／驗證的純函式包裝（design/02-payment-state-machine.md §3）。</summary>
public static class PspWebhookSignature
{
    public static string Sign(RSA privateKey, byte[] payload) =>
        Convert.ToBase64String(privateKey.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    public static bool Verify(RSA publicKey, byte[] payload, string? signatureBase64)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64))
        {
            return false;
        }

        try
        {
            byte[] signature = Convert.FromBase64String(signatureBase64);
            return publicKey.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (FormatException)
        {
            // 簽章 header 不是合法的 base64——當成驗證失敗，不是例外狀況。
            return false;
        }
    }
}
