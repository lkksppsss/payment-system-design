namespace PaymentSystem.Domain.Disputes;

/// <summary>爭議／Chargeback 狀態機。定義見 design/05-dispute-chargeback.md。</summary>
public enum DisputeStatus
{
    Pending,
    Won,
    Lost,
}
