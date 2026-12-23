using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Persistence;

/// <summary>
/// 所有 repository 共用同一個 Scoped 的 <see cref="PaymentSystemDbContext"/>，
/// 所以這一次 SaveChanges 就是一個資料庫交易——payment 狀態、ledger 分錄、
/// 冪等完成標記要嘛一起進去，要嘛一起不進去。
/// </summary>
public class EfUnitOfWork(PaymentSystemDbContext db) : IUnitOfWork
{
    public Task SaveChangesAsync() => db.SaveChangesAsync();
}
