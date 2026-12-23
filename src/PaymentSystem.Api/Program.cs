using PaymentSystem.Api.Idempotency;
using PaymentSystem.Api.Jobs;
using PaymentSystem.Api.Middleware;
using PaymentSystem.Api.Operations;
using PaymentSystem.Infrastructure;

using Quartz;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// use case 在 Features/Commands 與 Features/Queries 底下，跟這個 Program 同一個組件。
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<Program>());

// 冪等第二層（DB request log）。第一層是 [Idempotent] filter，註冊在 AddInfrastructure 裡。
builder.Services.AddScoped<IdempotencyGuard>();

// 資料庫、Redis、repository 的註冊都封在 Infrastructure 自己的 DependencyInjection.cs。
builder.Services.AddInfrastructure(builder.Configuration);

// 對帳排程（design/06-reconciliation.md）。08:00 是假設值，不是驗證過的 PSP 規格——
// 假設 PSP 報表台灣時間上午已就緒；真的接上 PSP 規格後要回頭校正這個時間點，可逆成本低。
// 過期授權自動釋放（2026-09-18，補 Voided 零呼叫路徑缺口）。09:00 排在對帳批次（08:00）之後，
// 純粹避免同時搶資源，沒有先後依賴關係——過期天數本身（6 天）才是實際生效的規則，見
// ExpireAuthorizationsHandler。
// 名稱、cron、預期間隔統一放在 JobSchedules（Quartz 註冊與心跳健康檢查共用，避免改了排程忘了改告警門檻）。
builder.Services.AddQuartz(q =>
{
    AddScheduledJob<ReconciliationJob>(q, JobSchedules.Reconciliation);
    AddScheduledJob<AuthorizationExpiryJob>(q, JobSchedules.AuthorizationExpiry);
    AddScheduledJob<ConservationCheckJob>(q, JobSchedules.ConservationCheck);
    AddScheduledJob<StuckScanJob>(q, JobSchedules.StuckScan);
    AddScheduledJob<OutboxRelayJob>(q, JobSchedules.OutboxRelay);
    AddScheduledJob<PspSpoolDrainJob>(q, JobSchedules.PspSpoolDrain);
});
builder.Services.AddQuartzHostedService(opts => opts.WaitForJobsToComplete = true);

// 營運：啟動補心跳起始列；定期偵測資料庫是否被還原（偵測到就自動關閉全域撥款）。
builder.Services.AddHostedService<JobHeartbeatSeeder>();
builder.Services.AddHostedService<DbRollbackDetector>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseRouting();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseMiddleware<ActorMiddleware>();

app.UseAuthorization();

app.MapControllers();

app.Run();

static void AddScheduledJob<TJob>(IQuartzBuilder q, JobSchedules.Schedule schedule) where TJob : class, IJob
{
    var key = new JobKey(schedule.Name);
    q.AddJob<TJob>(opts => opts.WithIdentity(key));
    q.AddTrigger(opts => opts
        .ForJob(key)
        .WithIdentity($"{schedule.Name}-trigger")
        .WithCronSchedule(schedule.Cron));
}

// 讓 PaymentSystem.Tests 能用 WebApplicationFactory<Program> 打進這個 pipeline
// （top-level statements 產生的 Program 預設是 internal，外部組件看不到）。
public partial class Program { }
