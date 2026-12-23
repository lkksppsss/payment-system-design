using PaymentSystem.Domain.Refunds;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// Refund 這個 Aggregate Root 的 repository，跟 IPaymentRepository 同一個角色分工。
/// </summary>
public interface IRefundRepository
{
    Refund? GetById(long id);

    /// <summary>對外邊界用：依 <see cref="Refund.PublicId"/> 查。</summary>
    Refund? GetByPublicId(Guid publicId);

    void Add(Refund refund);

    void Save(Refund refund);

    /// <summary>
    /// 撤銷一筆還沒真的提交的 <see cref="Add"/>——用在 Payment 那邊的樂觀並發衝突之後：
    /// 這筆 Refund 已經加進 change tracker，但同一次 SaveChanges 因 Payment.RowVersion
    /// 衝突整個失敗，沒有一筆真的寫進資料庫。若不撤銷，下一次 SaveChanges 還是會嘗試插入它
    /// ——跟 ILedgerRepository.Discard 同一個理由，見 design/04-concurrent-capture-protection.md。
    /// </summary>
    void Discard(Refund refund);

    /// <summary>比照 IPaymentRepository.ReloadAsync——Refund.RowVersion 衝突後重讀真實狀態。</summary>
    Task ReloadAsync(Refund refund);
}
