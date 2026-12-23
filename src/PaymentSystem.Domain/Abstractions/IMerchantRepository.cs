using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// Merchant 的 repository（2026-10-21 ID 遷移新增）。對外邊界（Authorize／撥款請求）收到的是商家的
/// <see cref="Merchant.PublicId"/>，要靠這裡解析成內部實體，之後內部一律傳 long Id。
/// 目前系統沒有「建立商家」的用例（商家資料由營運直接寫入），所以只提供查詢。
/// </summary>
public interface IMerchantRepository
{
    Merchant? GetByPublicId(Guid publicId);

    Merchant? GetById(long id);
}
