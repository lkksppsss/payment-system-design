using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>ICrossBorderTransferRepository 的 EF Core 實作，比照 EfPayoutRequestRepository（不呼叫 SaveChanges）。</summary>
public class EfCrossBorderTransferRepository(PaymentSystemDbContext db) : ICrossBorderTransferRepository
{
    public CrossBorderTransfer? GetByPublicId(Guid publicId) => db.CrossBorderTransfers.FirstOrDefault(t => t.PublicId == publicId);

    public CrossBorderTransfer? GetByBankReference(string bankReference) =>
        db.CrossBorderTransfers.FirstOrDefault(t => t.BankReference == bankReference);

    public void Add(CrossBorderTransfer transfer) => db.CrossBorderTransfers.Add(transfer);

    public void Save(CrossBorderTransfer transfer)
    {
        if (db.Entry(transfer).State == EntityState.Detached)
        {
            db.CrossBorderTransfers.Add(transfer);
        }
    }

    public void Discard(CrossBorderTransfer transfer) => db.Entry(transfer).State = EntityState.Detached;

    public Task ReloadAsync(CrossBorderTransfer transfer) => db.Entry(transfer).ReloadAsync();
}
