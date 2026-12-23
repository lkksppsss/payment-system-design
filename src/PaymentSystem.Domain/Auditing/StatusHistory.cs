namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 狀態變更歷史列的共同欄位（design/08-audit-trail.md）。**只准 INSERT**——沒有任何修改方法，
/// 也不經過 repository；DbContext 會擋掉對歷史列的 UPDATE／DELETE。
/// 五個實體各一張表（<see cref="PaymentHistory"/>／<see cref="PayoutHistory"/>／
/// <see cref="RefundHistory"/>／<see cref="DisputeHistory"/>／<see cref="ReserveHoldHistory"/>），
/// 這個基底類別本身不是 EF 實體，只是共用欄位的 C# 繼承。
/// </summary>
public abstract class StatusHistory
{
    /// <summary>內部主鍵：bigint IDENTITY。內部表，不建 PublicId。</summary>
    public long Id { get; private set; }

    /// <summary>對應實體的內部 Id（<c>Payment.Id</c> 等）。</summary>
    public long EntityId { get; private set; }

    /// <summary>變更前狀態；實體剛建立時為 null。</summary>
    public string? FromStatus { get; private set; }

    public string ToStatus { get; private set; } = string.Empty;

    public ActorType ActorType { get; private set; }

    public string ActorId { get; private set; } = string.Empty;

    public AuditReasonCode ReasonCode { get; private set; }

    /// <summary>人工操作的自由說明；AML 凍結／解除時放 <c>HoldReason</c>。</summary>
    public string? Note { get; private set; }

    public string CorrelationId { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }

    protected StatusHistory() { } // EF Core

    protected StatusHistory(
        long entityId, string? fromStatus, string toStatus, Actor actor,
        AuditReasonCode reasonCode, string? note, string correlationId, DateTimeOffset occurredAt)
    {
        EntityId = entityId;
        FromStatus = fromStatus;
        ToStatus = toStatus;
        ActorType = actor.Type;
        ActorId = actor.Id;
        ReasonCode = reasonCode;
        Note = note ?? actor.Note;
        CorrelationId = correlationId;
        OccurredAt = occurredAt;
    }
}

public class PaymentHistory : StatusHistory
{
    private PaymentHistory() { }
    public PaymentHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

public class PayoutHistory : StatusHistory
{
    private PayoutHistory() { }
    public PayoutHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

public class RefundHistory : StatusHistory
{
    private RefundHistory() { }
    public RefundHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

public class DisputeHistory : StatusHistory
{
    private DisputeHistory() { }
    public DisputeHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

public class ReserveHoldHistory : StatusHistory
{
    private ReserveHoldHistory() { }
    public ReserveHoldHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

/// <summary>商家撥款開關（<c>Merchant.PayoutsBlocked</c>）的變更：FromStatus／ToStatus 為 <c>PayoutsOpen</c>／<c>PayoutsBlocked</c>。</summary>
public class MerchantHistory : StatusHistory
{
    public const string Open = "PayoutsOpen";
    public const string Blocked = "PayoutsBlocked";

    private MerchantHistory() { }
    public MerchantHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}

/// <summary>
/// 全域撥款開關（design/08-launch-fear-list.md §7）的開關紀錄。開關本身存在 DB 之外（DB 還原會讓 DB 內的旗標回到舊值），
/// 所以不是追蹤中的實體變更，由開關的操作端直接新增這一列；<c>EntityId</c> 固定為 0（全系統只有一個開關）。
/// </summary>
public class PayoutGateHistory : StatusHistory
{
    public const string OpenState = "Open";
    public const string ClosedState = "Closed";

    private PayoutGateHistory() { }
    public PayoutGateHistory(string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(0, from, to, actor, reason, note, correlationId, at) { }
}

/// <summary>
/// B2B 跨境出款的狀態變更：報價、入帳、轉出、結果未知、送達、退匯、合規凍結、退款各一列。
/// 退匯與凍結解除都回到 <c>FundsReceived</c>，要靠 <see cref="AuditReasonCode"/> 區分（見 <see cref="AuditReasonMapper.ForCrossBorder"/>）。
/// </summary>
public class CrossBorderTransferHistory : StatusHistory
{
    private CrossBorderTransferHistory() { }
    public CrossBorderTransferHistory(long entityId, string? from, string to, Actor actor, AuditReasonCode reason, string? note, string correlationId, DateTimeOffset at)
        : base(entityId, from, to, actor, reason, note, correlationId, at) { }
}
