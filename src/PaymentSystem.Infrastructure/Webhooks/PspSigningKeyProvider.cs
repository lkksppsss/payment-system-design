using System.Security.Cryptography;

namespace PaymentSystem.Infrastructure.Webhooks;

/// <summary>
/// 本機模擬 PSP 的 RSA 金鑰，程序重啟後即更換。正式環境需使用合作方發布的驗簽公鑰。
/// </summary>
public sealed class PspSigningKeyProvider : IDisposable
{
    public RSA Rsa { get; } = RSA.Create(2048);

    public void Dispose() => Rsa.Dispose();
}
