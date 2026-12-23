namespace PaymentSystem.Domain.Notifications;

public enum MerchantNotificationType
{
    /// <summary>凍結中的授權已被系統過期取消，之後 AML 才解凍——請商家要求客戶重新授權
    /// （design/07-authorization-expiry-scale.md §6）。</summary>
    ReauthorizationRequired,
}
