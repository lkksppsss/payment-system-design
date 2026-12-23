using System.Collections.Concurrent;
using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Authorization;

// 模擬 PSP 在同一程序內依外部請求識別碼去重。重啟後只能依靠本地持久化證據。
public sealed class StubAuthorizationClient : IAuthorizationClient
{
    private readonly ConcurrentDictionary<string, (AuthorizationRequest Request, AuthorizationResult Result)> _records = new();

    public Task<AuthorizationResult> AuthorizeAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = _records.GetOrAdd(request.IdempotencyKey, _ =>
            (request, new AuthorizationResult(true, $"psp_auth_{Guid.NewGuid():N}", null)));
        if (entry.Request != request) throw new InvalidOperationException("PSP request mismatch");
        return Task.FromResult(entry.Result);
    }

    public Task<AuthorizationResult?> QueryAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_records.TryGetValue(request.IdempotencyKey, out var entry) &&
            entry.Request == request ? entry.Result : null);
    }
}
