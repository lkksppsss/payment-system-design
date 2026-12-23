namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 「當前操作者」服務（design/08-audit-trail.md，選項 B）。每個入口先設定——API middleware、
/// 排程 job、webhook 驗簽通過之後；handler 與 Domain 不填 Actor，稽核寫入時才讀取。
/// Scoped：每個請求／每次 job 執行各自一份。
/// </summary>
public interface IActorContext
{
    bool IsSet { get; }

    /// <summary>目前的操作者。尚未設定時丟 <see cref="ActorNotSetException"/>。</summary>
    Actor Current { get; }

    void Set(Actor actor);

    /// <summary>串起「同一次請求連帶改了哪些實體」，與 Log 使用同一個值。</summary>
    string CorrelationId { get; set; }

    /// <summary>
    /// 呼叫端要蓋過預設原因碼時設定（例：過期批次把 <c>Authorized→Voided</c> 標成
    /// <see cref="AuditReasonCode.AuthorizationExpired"/>，而不是預設的商家主動取消）。
    /// 只影響之後同一個 scope 內寫入的歷史列。
    /// </summary>
    AuditReasonCode? ReasonOverride { get; set; }
}

public sealed class ActorContext : IActorContext
{
    private Actor? _actor;

    public bool IsSet => _actor is not null;

    public Actor Current => _actor ?? throw new ActorNotSetException();

    public void Set(Actor actor) => _actor = actor ?? throw new ArgumentNullException(nameof(actor));

    public string CorrelationId { get; set; } = Guid.NewGuid().ToString("N");

    public AuditReasonCode? ReasonOverride { get; set; }
}
