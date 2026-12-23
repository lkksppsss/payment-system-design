namespace PaymentSystem.Domain.Idempotency;

/// <summary>商家、操作與 key 隔離的 request log。完成標記與業務資料同一交易提交。</summary>
public class IdempotencyRecord
{
    /// <summary>商家內部 ID，與操作、key 共同形成主鍵。插入衝突＝已有人佔位，等同 SETNX 回 false。</summary>
    public long MerchantId { get; private set; }
    public string Operation { get; private set; } = string.Empty;
    public string Key { get; private set; } = string.Empty;

    public string RequestHash { get; private set; } = string.Empty;

    public IdempotencyStatus Status { get; private set; } = IdempotencyStatus.InProgress;

    /// <summary>
    /// 重播用的原始結果（序列化後的 handler 回傳值）。
    /// **刻意不存 HTTP 狀態碼**：handler 不知道也不該知道自己會被翻譯成幾號，
    /// 狀態碼由 Controller 依這個結果重算——存了只會多一個會說謊的欄位
    /// （驗證時真的踩到：實際回 400，欄位裡卻是 200）。
    /// </summary>
    public string? ResponseBody { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>過期後同一個 key 可以重新使用。Stripe 用 24 小時，這裡沿用。</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    public static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(24);

    /// <summary>
    /// 樂觀並發權杖（2026-09-14，）。<see cref="Restart"/> 是原地把一筆已過期的記錄
    /// 重置成新一輪請求（UPDATE，不是 INSERT——範圍是複合主鍵，過期記錄的列還在，插不進第二筆）。
    /// 沒有這個權杖的話，兩個請求同時發現同一把過期的 key、同時 Restart，會各自覆寫一次，
    /// <see cref="PaymentSystem.Domain.Abstractions.IIdempotencyStore.TryStart"/> 靠主鍵衝突達成的「原子佔位」在這條路徑上就失效了——
    /// 這正是 <see cref="PaymentSystem.Domain.Abstractions.IIdempotencyStore"/> 原本的設計備忘裡點名「要修就要再加樂觀並發
    /// token」的那個縫隙，這裡補上。
    /// </summary>
    public byte[] RowVersion { get; private set; } = [];

    private IdempotencyRecord() { } // EF Core

    public static IdempotencyRecord Start(IdempotencyScope scope, string requestHash, DateTimeOffset now, TimeSpan? ttl = null)
    {
        return new IdempotencyRecord
        {
            MerchantId = scope.MerchantId,
            Operation = scope.Operation,
            Key = scope.Key,
            RequestHash = requestHash,
            // 在首次呼叫 PSP 前持久化。即使送出後程序中斷，也不能自動重送。
            Status = scope.Operation == IdempotencyOperations.Authorize
                ? IdempotencyStatus.OutcomeUnknown : IdempotencyStatus.InProgress,
            CreatedAt = now,
            ExpiresAt = now.Add(ttl ?? DefaultTtl),
        };
    }

    public void Complete(string? responseBody)
    {
        Status = IdempotencyStatus.Completed;
        ResponseBody = responseBody;
    }

    /// <summary>
    /// 把一筆已過期的記錄原地重置成新一輪請求——`Key`（主鍵）不變，其餘欄位全部重來。
    /// 呼叫前一定要先確認 <see cref="IsExpired"/> 為真，這裡不重複檢查。
    /// </summary>
    public void Restart(string requestHash, DateTimeOffset now, TimeSpan? ttl = null)
    {
        if (Operation == IdempotencyOperations.Authorize)
            throw new InvalidOperationException("Authorization keys cannot be recycled");
        RequestHash = requestHash;
        Status = IdempotencyStatus.InProgress;
        ResponseBody = null;
        CreatedAt = now;
        ExpiresAt = now.Add(ttl ?? DefaultTtl);
    }

    public bool IsExpired(DateTimeOffset now) => Operation != IdempotencyOperations.Authorize && now >= ExpiresAt;

    public bool MatchesRequest(string requestHash)
        => string.Equals(RequestHash, requestHash, StringComparison.Ordinal);
}
