namespace PaymentSystem.Domain.Auditing;

/// <summary>狀態變更的操作者類型（design/08-audit-trail.md）。<c>ActorId</c> 依類型放不同東西。</summary>
public enum ActorType
{
    /// <summary>商家 API 呼叫。ActorId 放商家識別。</summary>
    Merchant,

    /// <summary>維運手動操作。ActorId 放維運帳號，<c>Note</c> 必填。</summary>
    Operator,

    /// <summary>排程 job。ActorId 放 job 名稱。</summary>
    Job,

    /// <summary>PSP webhook。ActorId 放 event ID。</summary>
    PspWebhook,
}
