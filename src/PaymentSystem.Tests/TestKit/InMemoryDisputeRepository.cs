using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Disputes;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IDisputeRepository 的記憶體測試道具，跟 InMemoryRefundRepository 同一個角色。</summary>
public class InMemoryDisputeRepository : IDisputeRepository
{
    private readonly Dictionary<long, Dispute> _disputes = new();
    private readonly IdentitySequence _identity = new();

    public Dispute? GetById(long id)
    {
        lock (_disputes)
        {
            return _disputes.TryGetValue(id, out var dispute) ? dispute : null;
        }
    }

    public Dispute? GetByPublicId(Guid publicId)
    {
        lock (_disputes)
        {
            return _disputes.Values.FirstOrDefault(d => d.PublicId == publicId);
        }
    }

    public Dispute? GetByPaymentId(long paymentId)
    {
        lock (_disputes)
        {
            return _disputes.Values.FirstOrDefault(d => d.PaymentId == paymentId);
        }
    }

    public void Add(Dispute dispute)
    {
        lock (_disputes)
        {
            _identity.AssignIfUnset(dispute);
            _disputes[dispute.Id] = dispute;
        }
    }

    public void Save(Dispute dispute)
    {
        lock (_disputes)
        {
            _identity.AssignIfUnset(dispute);
            _disputes[dispute.Id] = dispute;
        }
    }

    public void Discard(Dispute dispute) { }

    public Task ReloadAsync(Dispute dispute) => Task.CompletedTask;
}
