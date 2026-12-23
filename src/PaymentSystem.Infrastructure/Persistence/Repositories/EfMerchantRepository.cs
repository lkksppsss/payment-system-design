using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

public class EfMerchantRepository(PaymentSystemDbContext db) : IMerchantRepository
{
    public Merchant? GetByPublicId(Guid publicId) => db.Merchants.FirstOrDefault(m => m.PublicId == publicId);

    public Merchant? GetById(long id) => db.Merchants.FirstOrDefault(m => m.Id == id);
}
