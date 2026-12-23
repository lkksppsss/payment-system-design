namespace PaymentSystem.Domain.Auditing;

/// <summary>
/// 有人要寫入受稽核的狀態變更，但入口沒有設定操作者。**直接丟例外，不悄悄記成 unknown**
/// （design/08-audit-trail.md：入口漏設要當場失敗）。
/// </summary>
public class ActorNotSetException() : InvalidOperationException(
    "尚未設定操作者（Actor）：入口（API／排程／webhook）必須先設定，才能寫入狀態變更");
