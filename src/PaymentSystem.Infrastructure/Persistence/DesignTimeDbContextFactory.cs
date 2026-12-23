using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Infrastructure.Persistence;

/// <summary>EF 工具只讀取明確提供的環境變數，避免在錯誤的資料庫執行 migration。</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PaymentSystemDbContext>
{
    public PaymentSystemDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<PaymentSystemDbContext>();
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__PaymentSystemDb")
            ?? throw new InvalidOperationException("Set ConnectionStrings__PaymentSystemDb before running EF migrations.");
        optionsBuilder.UseSqlServer(connectionString);
        return new PaymentSystemDbContext(optionsBuilder.Options, new ActorContext());
    }
}
