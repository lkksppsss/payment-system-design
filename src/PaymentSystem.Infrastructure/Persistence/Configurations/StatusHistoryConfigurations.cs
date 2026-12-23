using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Infrastructure.Persistence.Configurations;

/// <summary>
/// 五張狀態變更歷史表的共同設定（design/08-audit-trail.md，選項 B：各實體一張表）。
/// 基底類別 <see cref="StatusHistory"/> 不是 EF 實體（DbContext 有 Ignore），欄位直接落在各自的表上。
/// **沒有 FK 指回實體**：歷史是稽核憑證，不該因為實體被清理而連帶消失，也不該讓實體的寫入順序卡住歷史。
/// </summary>
public abstract class StatusHistoryConfiguration<T>(string tableName) : IEntityTypeConfiguration<T>
    where T : StatusHistory
{
    public void Configure(EntityTypeBuilder<T> entity)
    {
        entity.ToTable(tableName);
        entity.HasKey(h => h.Id);
        entity.Property(h => h.Id).ValueGeneratedOnAdd(); // bigint IDENTITY（內部表，不建 PublicId）
        entity.Property(h => h.FromStatus).HasMaxLength(20);
        entity.Property(h => h.ToStatus).IsRequired().HasMaxLength(20);
        entity.Property(h => h.ActorType).HasConversion<string>().HasMaxLength(20);
        entity.Property(h => h.ActorId).IsRequired().HasMaxLength(100);
        entity.Property(h => h.ReasonCode).HasConversion<string>().HasMaxLength(40);
        entity.Property(h => h.Note).HasMaxLength(1000); // nvarchar：人工說明多半是中文，varchar 會亂碼
        entity.Property(h => h.CorrelationId).IsRequired().HasMaxLength(64);

        // 「這筆實體從頭到現在發生過什麼」是最常見的查詢形狀。
        entity.HasIndex(h => new { h.EntityId, h.OccurredAt });
        // 「過去 30 天某個 job 取消了哪些」這類以操作者查詢。
        entity.HasIndex(h => new { h.ActorType, h.OccurredAt });
    }
}

public class PaymentHistoryConfiguration() : StatusHistoryConfiguration<PaymentHistory>("PaymentHistories");

public class PayoutHistoryConfiguration() : StatusHistoryConfiguration<PayoutHistory>("PayoutHistories");

public class RefundHistoryConfiguration() : StatusHistoryConfiguration<RefundHistory>("RefundHistories");

public class DisputeHistoryConfiguration() : StatusHistoryConfiguration<DisputeHistory>("DisputeHistories");

public class ReserveHoldHistoryConfiguration() : StatusHistoryConfiguration<ReserveHoldHistory>("ReserveHoldHistories");

public class MerchantHistoryConfiguration() : StatusHistoryConfiguration<MerchantHistory>("MerchantHistories");

public class PayoutGateHistoryConfiguration() : StatusHistoryConfiguration<PayoutGateHistory>("PayoutGateHistories");

public class CrossBorderTransferHistoryConfiguration() : StatusHistoryConfiguration<CrossBorderTransferHistory>("CrossBorderTransferHistories");
