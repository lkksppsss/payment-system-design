using PaymentSystem.Domain.Common;

namespace PaymentSystem.Domain.Abstractions;

/// <summary>目前匯率（來源最小單位 ÷ 目標最小單位）。真實系統由報價供應商提供，這裡是佔位。</summary>
public interface IFxRateProvider
{
    decimal GetRate(string sourceCurrency, string targetCurrency);
}

public enum BankSubmitOutcome
{
    /// <summary>銀行明確受理。</summary>
    Accepted,

    /// <summary>銀行明確拒絕（沒有扣款），可視為失敗處理。</summary>
    Rejected,

    /// <summary>timeout／連線中斷：**銀行端可能已受理**，不是失敗。</summary>
    Unknown,
}

public enum BankQueryOutcome
{
    /// <summary>銀行沒有這個參考編號：確定沒送出。</summary>
    NotFound,

    /// <summary>銀行已受理（在途）。</summary>
    Accepted,

    /// <summary>銀行沒有查詢介面：只能人工覆核。</summary>
    QueryUnsupported,
}

/// <summary>
/// 出款銀行。**每次送出必須帶穩定的 <c>reference</c>**（同一筆永遠同一個），
/// 讓銀行能去重：重送不會雙扣。
/// </summary>
public interface IBankTransferClient
{
    /// <summary>銀行是否提供依參考編號查詢的介面（決定 timeout 後能查還是只能人工覆核）。</summary>
    bool SupportsQuery { get; }

    Task<BankSubmitOutcome> SubmitAsync(string reference, Money amount, CancellationToken cancellationToken);

    Task<BankQueryOutcome> QueryAsync(string reference, CancellationToken cancellationToken);
}

/// <summary>制裁／AML 篩查（9d）。轉出前要查收款方（交易層）並用最新名單重掃付款方。</summary>
public interface ISanctionsScreeningClient
{
    Task<bool> HasHitAsync(Guid transferPublicId, CancellationToken cancellationToken);
}
