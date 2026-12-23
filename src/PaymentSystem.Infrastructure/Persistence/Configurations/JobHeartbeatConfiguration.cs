using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Operations;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

public class JobHeartbeatConfiguration : IEntityTypeConfiguration<JobHeartbeat>
{
    public void Configure(EntityTypeBuilder<JobHeartbeat> entity)
    {
        entity.HasKey(h => h.JobName);
        entity.Property(h => h.JobName).HasMaxLength(100);
    }
}
