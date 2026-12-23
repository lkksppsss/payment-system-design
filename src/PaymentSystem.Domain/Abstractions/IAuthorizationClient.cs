namespace PaymentSystem.Domain.Abstractions;

/// <summary>授權與結果查證。呼叫逾時不代表 PSP 未執行。</summary>
public interface IAuthorizationClient
{
    // null 代表沒有可核實的結果，禁止據此重新授權。
    Task<AuthorizationResult?> QueryAsync(AuthorizationRequest request, CancellationToken cancellationToken)
        => Task.FromResult<AuthorizationResult?>(null);

    Task<AuthorizationResult> AuthorizeAsync(AuthorizationRequest request, CancellationToken cancellationToken);
}

public sealed record AuthorizationRequest(long AmountMinorUnit, string Currency, string IdempotencyKey);

/// <summary><paramref name="PspTransactionId"/> 核准/拒絕都會有——實務上被拒的授權 PSP 也會給參考號
/// 供事後追溯（詐欺分析／申訴），不是只有核准才拿得到。</summary>
public sealed record AuthorizationResult(bool Approved, string PspTransactionId, string? DeclineReason);
