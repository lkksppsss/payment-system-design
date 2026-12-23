using PaymentSystem.Domain.Common;
using PaymentSystem.Domain.Ledger;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Prototypes;

public class LedgerConcurrencyTests
{
    // 2026-09-11 架構重整：只把 API 從「散裝 entries + AddEntries」換成
    // 「LedgerTransaction.Create + Add」，**併發構造與斷言維持原樣**（那是不可代勞的部分）。
    [Fact]
    public void ConcurrentWrites_NeverExposePartialTransaction()
    {
        var repository = new InMemoryLedgerRepository();
        var transaction = LedgerTransaction.Create(
            "Payment",
            1,
            [
                LedgerEntry.Debit("psp-clearing-account", new Money(100, "TWD")),
                LedgerEntry.Credit("merchant-payable", new Money(100, "TWD")),
            ]);
        // Id 由 DB（記憶體道具模擬 IDENTITY）在 Add 時指派；全新道具的第一筆一定是 1。
        const long transactionId = 1;

        var barrier = new Barrier(participantCount: 2);
        var readResults = new List<IReadOnlyList<LedgerEntry>>();

        var writerThread = new Thread(() =>
        {
            barrier.SignalAndWait(); // Wait for reader to be ready
            repository.Add(transaction);
        });

        var readerThread = new Thread(() =>
        {
            barrier.SignalAndWait(); // Wait for writer to be ready
            for (int i = 0; i < 10; i++)
            {
                var entries = repository.GetEntriesByTransactionId(transactionId);
                readResults.Add(entries);
                Thread.Sleep(10); // Simulate some delay between reads
            }
        });

        writerThread.Start();
        readerThread.Start();
        writerThread.Join();
        readerThread.Join();

        foreach (var entries in readResults)
        {
            Assert.True(entries.Count == 0 || entries.Count == transaction.Entries.Count,
                "Read a partial transaction, which should never happen.");
        }
    }
}
