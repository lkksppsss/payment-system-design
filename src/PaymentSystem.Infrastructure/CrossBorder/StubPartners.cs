using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Common;

namespace PaymentSystem.Infrastructure.CrossBorder;

/// <summary>固定匯率佔位（TWD→USD 31.5）。已知限制：換不出別的幣別對，也無法模擬匯率波動。</summary>
public class StubFxRateProvider : IFxRateProvider
{
    public decimal GetRate(string sourceCurrency, string targetCurrency) =>
        (sourceCurrency, targetCurrency) is ("TWD", "USD")
            ? 31.5m
            : throw new NotSupportedException($"Stub 只支援 TWD→USD（收到 {sourceCurrency}→{targetCurrency}）");
}

/// <summary>
/// 銀行佔位：固定受理、有查詢介面。**已知限制**：timeout／拒絕兩條路徑只能靠單元測試的替身驗證，
/// 不能用 dotnet run＋curl 端到端驗證（同 StubAuthorizationClient）。
/// </summary>
public class StubBankTransferClient : IBankTransferClient
{
    private readonly HashSet<string> _accepted = [];

    public bool SupportsQuery => true;

    public Task<BankSubmitOutcome> SubmitAsync(string reference, Money amount, CancellationToken cancellationToken)
    {
        lock (_accepted)
        {
            _accepted.Add(reference); // 同一個參考編號重送＝同一筆，銀行端去重
        }

        return Task.FromResult(BankSubmitOutcome.Accepted);
    }

    public Task<BankQueryOutcome> QueryAsync(string reference, CancellationToken cancellationToken)
    {
        lock (_accepted)
        {
            return Task.FromResult(_accepted.Contains(reference) ? BankQueryOutcome.Accepted : BankQueryOutcome.NotFound);
        }
    }
}

/// <summary>篩查佔位：永遠不命中。命中路徑只能靠單元測試。</summary>
public class StubSanctionsScreeningClient : ISanctionsScreeningClient
{
    public Task<bool> HasHitAsync(Guid transferPublicId, CancellationToken cancellationToken) => Task.FromResult(false);
}
