using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>IPayoutReservationRepository 的 EF Core 實作——單一 row，語意見介面說明。</summary>
public class EfPayoutReservationRepository(PaymentSystemDbContext db) : IPayoutReservationRepository
{
    public async Task<PayoutReservation> GetOrCreateAsync(long merchantId, string currency)
    {
        PayoutReservation? existing = await db.PayoutReservations
            .FirstOrDefaultAsync(x => x.MerchantId == merchantId && x.Currency == currency);
        if (existing is not null)
        {
            return existing;
        }

        // 只初始化空列，用同一條 SQL 的範圍鎖防止首次撥款同時插入。
        // 真正的額度異動仍與申請和冪等完成標記一起提交。
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.PayoutReservations (MerchantId, Currency, ReservedAmountMinorUnit)
            SELECT {merchantId}, {currency}, 0
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.PayoutReservations WITH (UPDLOCK, HOLDLOCK)
                WHERE MerchantId = {merchantId} AND Currency = {currency}
            )
            """);
        return await db.PayoutReservations.SingleAsync(r => r.MerchantId == merchantId && r.Currency == currency);
    }

    public void Save(PayoutReservation reservation)
    {
        if (db.Entry(reservation).State == EntityState.Detached)
        {
            db.PayoutReservations.Add(reservation);
        }
    }

    public Task ReloadAsync(PayoutReservation reservation) => db.Entry(reservation).ReloadAsync();
}
