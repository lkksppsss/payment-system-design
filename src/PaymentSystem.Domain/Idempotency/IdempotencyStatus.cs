namespace PaymentSystem.Domain.Idempotency;

/// <summary>外部授權在結果確定前維持 OutcomeUnknown。純本地操作使用 InProgress。</summary>
public enum IdempotencyStatus
{
    /// <summary>佔到位子、還沒做完。重送時回 409，叫對方稍後再試——不能回成功，也不能重做。</summary>
    InProgress,

    /// <summary>做完了且結果已記下。重送時重播原始回應（ADR-003：「查到有資料就回覆原本的處理結果」）。</summary>
    Completed,
    OutcomeUnknown,
}
