namespace PaymentSystem.Domain.Payments;

/// <summary>
/// 支付狀態機的狀態。定義見 design/02-payment-state-machine.md 的 mermaid 圖。
/// 終態：Captured、Voided、Failed（進入後不再轉換）。
/// IsOnHold 是疊加在這些狀態之上的旗標，不是狀態本身。
/// （Refunded 尚未加入——退款是單元 5 才設計的東西，還沒討論前不先佔位。）
/// </summary>
public enum PaymentStatus
{
    Created,
    Authorized,
    Captured,
    Voided,
    Failed,
}
