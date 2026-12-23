using System.Security.Cryptography;
using System.Text.Json;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Api.Idempotency;

/// <summary>資料庫負責請求佔位、內容比對及重播。外部授權不適用一般 TTL。</summary>
public class IdempotencyGuard(IIdempotencyStore store, IClock clock)
{
    /// <summary>
    /// 檢查這個 key 的狀態並決定要不要往下做。回傳值語意：
    /// <list type="bullet">
    /// <item><b>null</b>：這個 key 沒來過（已幫你佔好位子），handler 照常往下做。</item>
    /// <item><b>非 null</b>：上一次已經做完了，直接把這個結果回給商家，**不要重做**。</item>
    /// </list>
    /// 另外兩種狀況直接丟例外：參數不同（換 key）、前一次還在處理中（叫他等）。
    /// </summary>
    public TResponse? CheckOrStart<TResponse>(IdempotencyScope scope, object request) where TResponse : class
    {
        string requestHash = ComputeHash(request);
        if (store.HasLegacyKey(scope.Key))
            throw new RequestInProgressException(scope.Key); // 舊紀錄待人工核對，不重播、不執行。

        IdempotencyRecord? existing = store.Get(scope);
        if (existing is not null)
        {
            // 2026-09-14：過期就當它不存在，不必等背景清理批次先把那一列實際刪掉——
            // 靠 IdempotencyRecord.RowVersion 樂觀並發權杖擋住「兩條請求同時發現同一把過期
            // key、同時原地重置」的競態（見 design/04-idempotency-expiry-cleanup.md）。
            if (existing.IsExpired(clock.UtcNow))
            {
                if (!store.TryRestart(existing, requestHash, clock.UtcNow))
                {
                    // 輸掉了跟 TryStart 落敗同一種情況——有人搶先重置了這把過期的 key。
                    throw new RequestInProgressException(scope.Key);
                }

                return null;
            }

            if (!existing.MatchesRequest(requestHash))
            {
                throw new IdempotencyKeyReusedException(scope.Key);
            }

            if (existing.Status == IdempotencyStatus.Completed)
            {
                return Replay<TResponse>(existing);
            }

            if (scope.Operation == IdempotencyOperations.Authorize)
                throw new PendingAuthorizationException(scope.Key);
            throw new RequestInProgressException(scope.Key);
        }

        var record = IdempotencyRecord.Start(scope, requestHash, clock.UtcNow);
        if (!store.TryStart(record))
        {
            // 剛才那一瞬間有另一條請求搶先佔位成功——正是 IdempotencyRaceTests 原型重現的競態，
            // 只是這次靠 SQL Server 主鍵衝突而非 Redis SETNX。
            throw new RequestInProgressException(scope.Key);
        }

        return null;
    }

    /// <summary>
    /// 記下這次的結果供未來重播。**不提交**——由 handler 自己呼叫 <see cref="IUnitOfWork"/>，
    /// 讓業務資料與這個標記進同一個資料庫交易。
    /// </summary>
    public void Complete(IdempotencyScope scope, object? response)
    {
        IdempotencyRecord record = store.Get(scope)
            ?? throw new InvalidOperationException($"找不到 Idempotency-Key「{scope.Key}」的記錄，CheckOrStart 沒有先被呼叫？");

        store.MarkCompleted(record, response is null ? null : JsonSerializer.Serialize(response));
    }

    private static TResponse Replay<TResponse>(IdempotencyRecord record) where TResponse : class
    {
        if (record.ResponseBody is null)
        {
            throw new InvalidOperationException($"Idempotency-Key「{record.Key}」標記為已完成卻沒有存下回應，資料不一致。");
        }

        return JsonSerializer.Deserialize<TResponse>(record.ResponseBody)
               ?? throw new InvalidOperationException($"Idempotency-Key「{record.Key}」的回應解不開。");
    }

    /// <summary>
    /// ADR-003 的「請求內容 hash」：整個 command 序列化後雜湊。
    /// 重點是**金額之類的參數變了就比不過**，這樣才分得出「正常重試」與「同 key 拿去送別的東西」。
    /// </summary>
    private static string ComputeHash(object request)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, request.GetType())));
}

internal sealed class PendingAuthorizationException(string key) : RequestInProgressException(key);
