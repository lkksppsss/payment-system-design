namespace PaymentSystem.Api.Idempotency;

/// <summary>
/// 同一個 key 的前一次請求還沒做完。
/// **不能回成功**（可能根本沒做）、**也不能重做**（可能已經做了）——只能叫對方等。
/// 對應 ADR-003 的「查不到就回覆『處理中，請稍後』」。HTTP 上對應 409 Conflict。
/// </summary>
public class RequestInProgressException(string key)
    : InvalidOperationException($"Idempotency-Key「{key}」的前一次請求仍在處理中，請稍後重試。")
{
    public string Key { get; } = key;
}

/// <summary>
/// 同一個 key 被拿去送不同參數的請求（例如商家改了金額卻沿用舊 key）。
/// 對應 ADR-003 的「不一樣就直接擋掉，要求換新 key」。HTTP 上對應 422。
/// </summary>
public class IdempotencyKeyReusedException(string key)
    : InvalidOperationException($"Idempotency-Key「{key}」已經用在內容不同的請求上，請換一個新的 key。")
{
    public string Key { get; } = key;
}
