using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IAuthorizationClient 的測試道具——沒有真實 PSP 可打，測試自己決定核准/拒絕結果。</summary>
public class FakeAuthorizationClient : IAuthorizationClient
{
    public bool Approved { get; set; } = true;
    public string PspTransactionId { get; set; } = $"psp_auth_test_{Guid.NewGuid():N}";
    public string? DeclineReason { get; set; }
    public int CallCount { get; private set; }

    public Task<AuthorizationResult> AuthorizeAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        CallCount++;
        return Task.FromResult(new AuthorizationResult(Approved, PspTransactionId, DeclineReason));
    }
}
