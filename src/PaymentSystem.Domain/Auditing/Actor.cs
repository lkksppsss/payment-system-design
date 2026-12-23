namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 一次操作的操作者（design/08-audit-trail.md）。**維運手動操作時 <c>Note</c> 必填**——
/// 否則人工操作會留下空白或「test」這種沒有資訊的紀錄。
/// </summary>
public sealed record Actor
{
    public ActorType Type { get; }
    public string Id { get; }
    public string? Note { get; }

    public Actor(ActorType type, string id, string? note = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("ActorId 不可為空", nameof(id));
        }

        if (type == ActorType.Operator && string.IsNullOrWhiteSpace(note))
        {
            throw new ArgumentException("維運手動操作必須填寫說明（Note）", nameof(note));
        }

        Type = type;
        Id = id;
        Note = string.IsNullOrWhiteSpace(note) ? null : note;
    }

    public static Actor Job(string jobName) => new(ActorType.Job, jobName);

    public static Actor PspWebhook(string eventId) => new(ActorType.PspWebhook, eventId);
}
