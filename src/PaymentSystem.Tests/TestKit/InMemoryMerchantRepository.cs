using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Tests.TestKit;

/// <summary>
/// IMerchantRepository 的記憶體測試道具。正式系統沒有「建立商家」用例（商家由營運直接寫入），
/// 所以 <see cref="Add"/> 只是測試用的種子入口：模擬「商家已存在於資料庫」，並模擬 IDENTITY 指派 Id。
/// </summary>
public class InMemoryMerchantRepository : IMerchantRepository
{
    private readonly List<Merchant> _merchants = [];
    private readonly IdentitySequence _identity = new();

    public Merchant Add(string name = "測試商家")
    {
        var merchant = new Merchant(name);
        lock (_merchants)
        {
            _identity.AssignIfUnset(merchant);
            _merchants.Add(merchant);
        }

        return merchant;
    }

    public Merchant? GetByPublicId(Guid publicId)
    {
        lock (_merchants)
        {
            return _merchants.FirstOrDefault(m => m.PublicId == publicId);
        }
    }

    public Merchant? GetById(long id)
    {
        lock (_merchants)
        {
            return _merchants.FirstOrDefault(m => m.Id == id);
        }
    }
}
