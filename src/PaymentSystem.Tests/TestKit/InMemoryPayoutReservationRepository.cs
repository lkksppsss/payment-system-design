using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payouts;

namespace PaymentSystem.Tests.TestKit;

/// <summary>IPayoutReservationRepository 的記憶體測試道具——一個商家、一個幣別一列，語意見介面說明。</summary>
public class InMemoryPayoutReservationRepository : IPayoutReservationRepository
{
    private readonly Dictionary<(long MerchantId, string Currency), PayoutReservation> _reservations = [];

    public Task<PayoutReservation> GetOrCreateAsync(long merchantId, string currency)
    {
        lock (this)
        {
            var key = (merchantId, currency);
            if (!_reservations.TryGetValue(key, out PayoutReservation? reservation))
            {
                reservation = PayoutReservation.CreateEmpty(merchantId, currency);
                _reservations[key] = reservation;
            }

            return Task.FromResult(reservation);
        }
    }

    public void Save(PayoutReservation reservation)
    {
        lock (this)
        {
            _reservations[(reservation.MerchantId, reservation.Currency)] = reservation;
        }
    }

    /// <summary>記憶體道具沒有「還沒提交的變更」這回事——No-op，比照 InMemoryPaymentRepository.ReloadAsync。</summary>
    public Task ReloadAsync(PayoutReservation reservation) => Task.CompletedTask;
}
