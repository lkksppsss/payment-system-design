using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Tests.TestKit;

public class InMemoryCrossBorderTransferRepository : ICrossBorderTransferRepository
{
    private readonly List<CrossBorderTransfer> _transfers = [];
    private readonly IdentitySequence _identity = new();

    public CrossBorderTransfer? GetByPublicId(Guid publicId) => _transfers.FirstOrDefault(t => t.PublicId == publicId);

    public CrossBorderTransfer? GetByBankReference(string bankReference) => _transfers.FirstOrDefault(t => t.BankReference == bankReference);

    public void Add(CrossBorderTransfer transfer) => Save(transfer);

    public void Save(CrossBorderTransfer transfer)
    {
        _identity.AssignIfUnset(transfer);
        if (!_transfers.Contains(transfer))
        {
            _transfers.Add(transfer);
        }
    }

    public void Discard(CrossBorderTransfer transfer) { }

    public Task ReloadAsync(CrossBorderTransfer transfer) => Task.CompletedTask;
}

public class FakeFxRateProvider(decimal rate = 31.5m) : IFxRateProvider
{
    public decimal Rate { get; set; } = rate;

    public decimal GetRate(string sourceCurrency, string targetCurrency) => Rate;
}

public class FakeBankTransferClient : IBankTransferClient
{
    public bool SupportsQuery { get; set; } = true;

    /// <summary>下一次 Submit 的結果；Unknown 模擬 timeout 但銀行端實際已受理（見 <see cref="BankAcceptsOnUnknown"/>）。</summary>
    public BankSubmitOutcome NextSubmit { get; set; } = BankSubmitOutcome.Accepted;

    public bool BankAcceptsOnUnknown { get; set; }

    public List<string> SubmittedReferences { get; } = [];

    private readonly HashSet<string> _bankSideAccepted = [];

    public Task<BankSubmitOutcome> SubmitAsync(string reference, Money amount, CancellationToken cancellationToken)
    {
        SubmittedReferences.Add(reference);
        if (NextSubmit == BankSubmitOutcome.Accepted || (NextSubmit == BankSubmitOutcome.Unknown && BankAcceptsOnUnknown))
        {
            _bankSideAccepted.Add(reference); // 銀行以參考編號去重：集合不會因重送變多
        }

        return Task.FromResult(NextSubmit);
    }

    public int BankSideAcceptedCount => _bankSideAccepted.Count;

    public Task<BankQueryOutcome> QueryAsync(string reference, CancellationToken cancellationToken) =>
        Task.FromResult(_bankSideAccepted.Contains(reference) ? BankQueryOutcome.Accepted : BankQueryOutcome.NotFound);
}

public class FakeSanctionsScreeningClient : ISanctionsScreeningClient
{
    public bool Hit { get; set; }

    public Task<bool> HasHitAsync(Guid transferPublicId, CancellationToken cancellationToken) => Task.FromResult(Hit);
}
