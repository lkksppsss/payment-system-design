using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IPayoutRequestRepository 的記憶體測試道具，比照 InMemoryRefundRepository。</summary>
public class InMemoryPayoutRequestRepository : IPayoutRequestRepository
{
    private readonly Dictionary<long, PayoutRequest> _payoutRequests = new();
    private readonly IdentitySequence _identity = new();

    public PayoutRequest? GetById(long id)
    {
        lock (_payoutRequests)
        {
            return _payoutRequests.TryGetValue(id, out var payoutRequest) ? payoutRequest : null;
        }
    }

    public PayoutRequest? GetByPublicId(Guid publicId)
    {
        lock (_payoutRequests)
        {
            return _payoutRequests.Values.FirstOrDefault(p => p.PublicId == publicId);
        }
    }

    public void Add(PayoutRequest payoutRequest)
    {
        lock (_payoutRequests)
        {
            _identity.AssignIfUnset(payoutRequest);
            _payoutRequests[payoutRequest.Id] = payoutRequest;
        }
    }

    public void Save(PayoutRequest payoutRequest)
    {
        lock (_payoutRequests)
        {
            _identity.AssignIfUnset(payoutRequest);
            _payoutRequests[payoutRequest.Id] = payoutRequest;
        }
    }

    public void Discard(PayoutRequest payoutRequest) { }

    public Task ReloadAsync(PayoutRequest payoutRequest) => Task.CompletedTask;
}
