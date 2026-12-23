using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IRefundRepository 的記憶體測試道具，跟 InMemoryPaymentRepository 同一個角色。</summary>
public class InMemoryRefundRepository : IRefundRepository
{
    private readonly Dictionary<long, Refund> _refunds = new();
    private readonly IdentitySequence _identity = new();

    public Refund? GetById(long id)
    {
        lock (_refunds)
        {
            return _refunds.TryGetValue(id, out var refund) ? refund : null;
        }
    }

    public Refund? GetByPublicId(Guid publicId)
    {
        lock (_refunds)
        {
            return _refunds.Values.FirstOrDefault(r => r.PublicId == publicId);
        }
    }

    public void Add(Refund refund)
    {
        lock (_refunds)
        {
            _identity.AssignIfUnset(refund);
            _refunds[refund.Id] = refund;
        }
    }

    public void Save(Refund refund)
    {
        lock (_refunds)
        {
            _identity.AssignIfUnset(refund);
            _refunds[refund.Id] = refund;
        }
    }

    /// <summary>記憶體道具沒有「還沒提交的變更」這回事——No-op，比照 InMemoryPaymentRepository.ReloadAsync。</summary>
    public void Discard(Refund refund) { }

    public Task ReloadAsync(Refund refund) => Task.CompletedTask;
}
