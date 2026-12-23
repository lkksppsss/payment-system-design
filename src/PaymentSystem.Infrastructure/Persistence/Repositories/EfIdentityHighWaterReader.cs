using Microsoft.EntityFrameworkCore;

using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Persistence.Repositories;

/// <summary>
/// 讀 <c>LedgerTransactions</c> 目前的 IDENTITY 值。用 <c>IDENT_CURRENT</c> 而不是 <c>MAX(Id)</c>：
/// 清資料（DELETE）不會讓 IDENTITY 倒退，所以不會誤判成還原；真正從備份還原才會回到較小的值。
/// </summary>
public class EfIdentityHighWaterReader(PaymentSystemDbContext db) : IIdentityHighWaterReader
{
    public async Task<long> GetLedgerTransactionIdentityAsync()
    {
        decimal value = await db.Database
            .SqlQuery<decimal>($"SELECT IDENT_CURRENT('LedgerTransactions') AS [Value]")
            .FirstAsync();

        return (long)value;
    }
}
