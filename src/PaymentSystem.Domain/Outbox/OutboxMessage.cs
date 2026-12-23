namespace PaymentSystem.Domain.Outbox;

public enum OutboxStatus
{
    /// <summary>等待送出，或送失敗後等下次重送。</summary>
    Pending,

    Delivered,

    /// <summary>放棄（死信）：超過時間窗仍失敗，或遇到不該重送的錯誤。維運可重放，商家也可用拉取介面補撈。</summary>
    Dead,
}

/// <summary>
/// 要送給商家的事件（Outbox，design/04-outbox-retry.md、design/08-stuck-detection-and-outbox-giveup.md）。
/// 事件與狀態變更**同一個交易**寫入，所以不會丟；代價是**可能重複**——重送、重放、商家拉取都可能讓商家
/// 收到同一個事件兩次，所以事件帶穩定的 <see cref="EventId"/>，契約要求商家用它去重。
/// 事件到達順序不保證，商家應以 Payment 當下狀態為準。
/// </summary>
public class OutboxMessage
{
    /// <summary>內部主鍵：bigint IDENTITY，單調遞增——同時是商家拉取介面的游標（「這個 Id 之後的所有事件」）。</summary>
    public long Id { get; private set; }

    /// <summary>對外的穩定事件識別，商家去重用。建立後不變，重放也不變。</summary>
    public Guid EventId { get; private set; } = Guid.NewGuid();

    public long MerchantId { get; private set; }

    public string EventType { get; private set; } = string.Empty;

    /// <summary>事件內容（JSON）。</summary>
    public string Payload { get; private set; } = string.Empty;

    public OutboxStatus Status { get; private set; } = OutboxStatus.Pending;

    public int AttemptCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>放棄時間窗的起點。建立時等於 <see cref="CreatedAt"/>；重放後重新起算，否則一重放就立刻又超過窗。</summary>
    public DateTimeOffset WindowStartedAt { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public DateTimeOffset? DeadAt { get; private set; }

    public string? DeadReason { get; private set; }

    /// <summary>樂觀並發權杖：多個搬運程序同時撈到同一筆時，只有一個能更新結果。</summary>
    public byte[] RowVersion { get; private set; } = [];

    private OutboxMessage() { } // EF Core

    public static OutboxMessage Create(long merchantId, string eventType, string payload, DateTimeOffset? now = null)
    {
        if (merchantId <= 0)
        {
            throw new ArgumentException("MerchantId 不可為空", nameof(merchantId));
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new ArgumentException("事件類型不可為空", nameof(eventType));
        }

        DateTimeOffset at = now ?? DateTimeOffset.UtcNow;
        return new OutboxMessage
        {
            MerchantId = merchantId,
            EventType = eventType,
            Payload = payload,
            CreatedAt = at,
            WindowStartedAt = at,
            NextAttemptAt = at,
        };
    }

    public void MarkDelivered(DateTimeOffset now)
    {
        Status = OutboxStatus.Delivered;
        AttemptCount++;
        DeliveredAt = now;
        LastError = null;
    }

    /// <summary>送失敗但還會重送：記錄次數與錯誤，排下次時間。</summary>
    public void RecordFailure(string error, DateTimeOffset nextAttemptAt)
    {
        AttemptCount++;
        LastError = Truncate(error);
        NextAttemptAt = nextAttemptAt;
    }

    /// <summary>放棄，進死信。</summary>
    public void MarkDead(DateTimeOffset now, string reason, string? lastError = null)
    {
        Status = OutboxStatus.Dead;
        AttemptCount++;
        DeadAt = now;
        DeadReason = Truncate(reason);
        if (lastError is not null)
        {
            LastError = Truncate(lastError);
        }
    }

    /// <summary>維運重放：只有死信能重放；次數歸零、時間窗重新起算，排成立刻重送。回傳是否真的重放。</summary>
    public bool Replay(DateTimeOffset now)
    {
        if (Status != OutboxStatus.Dead)
        {
            return false;
        }

        Status = OutboxStatus.Pending;
        AttemptCount = 0;
        WindowStartedAt = now;
        NextAttemptAt = now;
        DeadAt = null;
        DeadReason = null;
        return true;
    }

    private static string? Truncate(string? text) => text is null || text.Length <= 500 ? text : text[..500];
}
