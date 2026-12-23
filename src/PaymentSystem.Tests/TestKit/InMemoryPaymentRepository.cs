using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payments;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// IPaymentRepository 的記憶體測試道具，跟 Ledger 那邊的 InMemoryLedgerRepository 同一個角色——
/// 只給單元測試用，正式執行路徑不會、也不該引用到這個類別（它在 Tests 專案裡，
/// PaymentSystem.Api 依賴方向上引用不到）。
/// </summary>
public class InMemoryPaymentRepository : IPaymentRepository
{
    private readonly Dictionary<long, Payment> _payments = new();
    private readonly IdentitySequence _identity = new();

    public Payment? GetById(long id)
    {
        lock (_payments)
        {
            return _payments.TryGetValue(id, out var payment) ? payment : null;
        }
    }

    public Payment? GetByPublicId(Guid publicId)
    {
        lock (_payments)
        {
            return _payments.Values.FirstOrDefault(p => p.PublicId == publicId);
        }
    }

    public Payment? GetByPspTransactionId(string pspTransactionId)
    {
        lock (_payments)
        {
            return _payments.Values.FirstOrDefault(p => p.PspTransactionId == pspTransactionId);
        }
    }

    public void Save(Payment payment)
    {
        lock (_payments)
        {
            _identity.AssignIfUnset(payment); // 模擬 IDENTITY：第一次存檔才有 Id
            _payments[payment.Id] = payment;
        }
    }

    /// <summary>
    /// 記憶體道具沒有「並發衝突後重讀」這回事——這個字典裡就只有一份 <see cref="Payment"/>
    /// 參考，`Save` 覆寫的就是同一個物件，沒有第二份「資料庫真實狀態」可以回頭讀。No-op。
    /// </summary>
    public Task ReloadAsync(Payment payment) => Task.CompletedTask;

    public Task<IReadOnlyList<Payment>> GetCapturedBetweenAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, int bucketNo)
    {
        lock (_payments)
        {
            IReadOnlyList<Payment> result = _payments.Values
                .Where(p => p.PspBucket == bucketNo && p.Status == PaymentStatus.Captured && p.CapturedAt >= fromInclusive && p.CapturedAt < toExclusive)
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<Payment>> GetAuthorizedBeforeAsync(DateTimeOffset cutoff, int take, AuthorizedCursor? after = null)
    {
        lock (_payments)
        {
            IEnumerable<Payment> query = _payments.Values
                .Where(p => p.Status == PaymentStatus.Authorized && p.AuthorizedAt < cutoff);

            if (after is not null)
            {
                query = query.Where(p =>
                    p.AuthorizedAt > after.AuthorizedAt ||
                    (p.AuthorizedAt == after.AuthorizedAt && p.Id > after.Id));
            }

            IReadOnlyList<Payment> result = query
                .OrderBy(p => p.AuthorizedAt)
                .ThenBy(p => p.Id)
                .Take(take)
                .ToList();
            return Task.FromResult(result);
        }
    }
}
