using PaymentSystem.Domain.Disputes;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>Dispute 這個 Aggregate Root 的 repository，跟 IRefundRepository 同一個角色分工。</summary>
public interface IDisputeRepository
{
    Dispute? GetById(long id);

    /// <summary>對外邊界用：依 <see cref="Dispute.PublicId"/> 查。</summary>
    Dispute? GetByPublicId(Guid publicId);

    /// <summary>用在建立前的預先檢查——UNIQUE constraint 是最後防線，這裡是給友善錯誤訊息用的。</summary>
    Dispute? GetByPaymentId(long paymentId);

    void Add(Dispute dispute);

    void Save(Dispute dispute);

    /// <summary>撤銷一筆還沒真的提交的 Add，跟 IRefundRepository.Discard 同一個理由。</summary>
    void Discard(Dispute dispute);

    Task ReloadAsync(Dispute dispute);
}
