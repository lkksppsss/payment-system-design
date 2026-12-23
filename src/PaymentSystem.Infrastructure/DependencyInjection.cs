using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Infrastructure.Authorization;
using PaymentSystem.Infrastructure.CrossBorder;
using PaymentSystem.Infrastructure.Idempotency;
using PaymentSystem.Infrastructure.Operations;
using PaymentSystem.Infrastructure.Outbox;
using PaymentSystem.Infrastructure.Persistence;
using PaymentSystem.Infrastructure.Persistence.Repositories;
using PaymentSystem.Infrastructure.Reconciliation;
using PaymentSystem.Infrastructure.Webhooks;

using StackExchange.Redis;

namespace PaymentSystem.Infrastructure;

/// <summary>
/// 基礎建設層自己宣告「我有哪些實作、要怎麼註冊」，Program.cs 只呼叫 AddInfrastructure()
/// ——這樣 Api 專案不需要 using 到任何實作型別，依賴方向才守得住。
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<PaymentSystemDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("PaymentSystemDb")));

        // 稽核：每個請求／每次 job 執行一份「當前操作者」，入口設定、DbContext 存檔時讀取。
        services.AddScoped<IActorContext, ActorContext>();

        services.AddScoped<IPaymentRepository, EfPaymentRepository>();
        services.AddScoped<IRefundRepository, EfRefundRepository>();
        services.AddScoped<IMerchantRepository, EfMerchantRepository>();
        services.AddScoped<IDisputeRepository, EfDisputeRepository>();
        services.AddScoped<ILedgerRepository, EfLedgerRepository>();
        services.AddScoped<IPayoutRequestRepository, EfPayoutRequestRepository>();
        services.AddScoped<IPayoutReservationRepository, EfPayoutReservationRepository>();
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();

        // 跨境出款。沒有真實銀行／報價／篩查供應商，三個都是佔位版（見各 Stub 類別的已知限制）。
        services.AddScoped<ICrossBorderTransferRepository, EfCrossBorderTransferRepository>();
        services.AddSingleton<IFxRateProvider, StubFxRateProvider>();
        services.AddSingleton<IBankTransferClient, StubBankTransferClient>();
        services.AddSingleton<ISanctionsScreeningClient, StubSanctionsScreeningClient>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();

        // 營運：守恆檢查、排程心跳、全域撥款開關（開關存在 DB 之外，見 FilePayoutGate）。
        services.AddScoped<IConservationQueries, EfConservationQueries>();
        services.AddScoped<IStuckStateQueries, EfStuckStateQueries>();
        services.AddScoped<IJobHeartbeatRepository, EfJobHeartbeatRepository>();
        services.AddScoped<IPayoutGateHistoryRepository, EfPayoutGateHistoryRepository>();
        services.AddScoped<IIdentityHighWaterReader, EfIdentityHighWaterReader>();
        services.AddSingleton<IPayoutGate, FilePayoutGate>();

        // Outbox（design/08-stuck-detection-and-outbox-giveup.md）。沒有真實商家端點可接，StubMerchantWebhookClient 是佔位版。
        services.AddScoped<IOutboxRepository, EfOutboxRepository>();
        services.AddSingleton<MerchantWebhookStubSettings>();
        services.AddScoped<IMerchantWebhookClient, StubMerchantWebhookClient>();
        services.AddSingleton<IClock, SystemClock>();

        // 對帳。沒有真實 PSP 可接，StubPspSettlementReportClient 是佔位版（design/06-reconciliation.md）。
        services.AddScoped<IReconciliationRepository, EfReconciliationRepository>();
        services.AddScoped<IMerchantNotificationRepository, EfMerchantNotificationRepository>();
        services.AddSingleton<ReconciliationReportOverrideStore>();
        services.AddScoped<IPspSettlementReportClient, StubPspSettlementReportClient>();

        // 授權 API＋webhook 契約（2026-09-17 補：design/01-funds-flow.md／design/02-payment-state-machine.md
        // 定案後從沒真的落地過）。沒有真實 PSP，StubAuthorizationClient 固定核准；
        // PspSigningKeyProvider 程序啟動時自產一組 RSA 金鑰對模擬 PSP 的簽章金鑰。
        services.AddSingleton<IAuthorizationClient, StubAuthorizationClient>();

        // PSP 結果的 write-ahead 暫存（本機檔案版，單機限制見 IPspResultSpool）。
        services.AddSingleton<IPspResultSpool, FilePspResultSpool>();
        services.AddSingleton<PspSigningKeyProvider>();
        services.AddScoped<IWebhookSignatureVerifier, RsaWebhookSignatureVerifier>();

        AddIdempotencyFastGate(services, configuration);

        return services;
    }

    /// <summary>
    /// 冪等第一層（並發快速擋）。有設定 Redis 就走 Redis，沒有就退回程序內的記憶體版本。
    /// **記憶體版本在多台機器下是錯的**（每台各鎖各的），只適合本機開發；
    /// 正式環境沒有 Redis 連線字串就應該直接啟動失敗，而不是安靜地退化——
    /// 這裡先用最笨的作法（可逆成本便宜），等真的要部署再補那道檢查。
    /// </summary>
    private static void AddIdempotencyFastGate(IServiceCollection services, IConfiguration configuration)
    {
        string? redisConnection = configuration.GetConnectionString("Redis");

        if (string.IsNullOrWhiteSpace(redisConnection))
        {
            services.AddSingleton<IIdempotencyFastGate, InMemoryIdempotencyFastGate>();
            return;
        }

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnection));
        services.AddSingleton<IIdempotencyFastGate, RedisIdempotencyFastGate>();
    }
}
