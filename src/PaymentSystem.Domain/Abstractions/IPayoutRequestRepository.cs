using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>PayoutRequest 這個 Aggregate Root 的 repository，跟 IRefundRepository 同一個角色分工。</summary>
public interface IPayoutRequestRepository
{
    PayoutRequest? GetById(long id);

    /// <summary>對外邊界用：依 <see cref="PayoutRequest.PublicId"/> 查。</summary>
    PayoutRequest? GetByPublicId(Guid publicId);

    void Add(PayoutRequest payoutRequest);

    void Save(PayoutRequest payoutRequest);

    /// <summary>撤銷一筆還沒真的提交的 <see cref="Add"/>，比照 IRefundRepository.Discard。</summary>
    void Discard(PayoutRequest payoutRequest);

    Task ReloadAsync(PayoutRequest payoutRequest);
}
