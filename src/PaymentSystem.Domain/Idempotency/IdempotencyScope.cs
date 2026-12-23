using System.Security.Cryptography;
using System.Text.Json;

namespace PaymentSystem.Domain.Idempotency;

public sealed record IdempotencyScope
{
    public long MerchantId { get; }
    public string Operation { get; }
    public string Key { get; }

    public IdempotencyScope(long merchantId, string operation, string key)
    {
        if (merchantId <= 0) throw new ArgumentOutOfRangeException(nameof(merchantId));
        if (string.IsNullOrWhiteSpace(operation) || operation.Length > 40)
            throw new ArgumentException("Invalid operation", nameof(operation));
        if (!IsValidKey(key)) throw new ArgumentException("Invalid Idempotency-Key", nameof(key));
        MerchantId = merchantId;
        Operation = operation;
        Key = key;
    }

    public static bool IsValidKey(string? key) => !string.IsNullOrWhiteSpace(key)
        && key.Length <= 255 && key == key.Trim();

    public string StorageKey => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { MerchantId, Operation, Key })));
}

public static class IdempotencyOperations
{
    public const string Authorize = "Authorize";
    public const string Capture = "Capture";
    public const string Void = "Void";
    public const string Refund = "Refund";
    public const string Payout = "Payout";
    public const string PspWebhook = "PspWebhook";
    public const string CrossBorderCreate = "CrossBorderCreate";
}
