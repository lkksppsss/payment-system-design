using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// ADR-003 的 request log 存取介面。
///
/// **兩個方法的提交時機刻意不同，這是整個機制的關鍵**：
///
/// - <see cref="TryStart"/> **必須自己獨立提交**。佔位若跟業務資料同一個交易，
///   在提交之前別人根本看不到它，SETNX 的「先搶先贏」就不存在了。
/// - <see cref="MarkCompleted"/> **不得自己提交**，要跟 payment 狀態、ledger 分錄
///   由 <see cref="IUnitOfWork"/> 一次提交。否則會出現「帳記了但冪等記錄還停在 InProgress」，
///   下一次重送就重複記帳——冪等機制自己製造出它要防的問題。
///
/// 由此推出一個必然存在的縫隙：**佔位成功、業務交易失敗**時，記錄會卡在 InProgress。
/// 這是刻意接受的——卡住的 key 會在 TTL 到期後釋放，而「卡住」遠好過「重複扣款」。
/// 要縮短這個窗口就得引入補償流程（單元 4 的 outbox 題材）。
/// </summary>
public interface IIdempotencyStore
{
    IdempotencyRecord? Get(IdempotencyScope scope);

    bool HasLegacyKey(string key);

    /// <summary>
    /// 原子佔位並**立即提交**：key 不存在才寫得進去，已存在回 false。
    /// 語意等同 Redis SETNX；EF 實作靠主鍵衝突達成同樣效果。
    /// </summary>
    bool TryStart(IdempotencyRecord record);

    /// <summary>
    /// 標記完成並記下要重播的回應。**不提交**，由 <see cref="IUnitOfWork"/> 統一提交。
    /// </summary>
    void MarkCompleted(IdempotencyRecord record, string? responseBody);

    /// <summary>只清理可過期的本地操作。未決與已完成的授權均排除。</summary>
    int RemoveExpired(DateTimeOffset now);

    /// <summary>只回收長時間未完成的本地佔位。</summary>
    int RemoveStaleInProgress(DateTimeOffset createdBefore);

    /// <summary>利用 RowVersion 競爭過期本地佔位，授權不得重置。</summary>
    bool TryRestart(IdempotencyRecord record, string requestHash, DateTimeOffset now);
}
