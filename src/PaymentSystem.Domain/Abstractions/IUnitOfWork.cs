namespace PaymentSystem.Domain.Abstractions;

/// <summary>
/// 交易邊界。**這是 capture 這條路徑上最該被問的一題的答案**——
/// 「payment 改成 Captured 但三筆分錄寫失敗，會怎樣？」
///
/// 重整前 <c>EfPaymentRepository.Save</c> 與 <c>EfLedgerRepository.AddEntries</c>
/// 各自呼叫一次 <c>SaveChanges</c>，是兩個獨立交易——中間斷掉就會出現
/// 「狀態已 Captured 但帳沒記」。現在 repository 只動 change tracker，
/// 由這裡一次提交，**狀態、分錄、冪等記錄三者同生共死**。
/// </summary>
public interface IUnitOfWork
{
    Task SaveChangesAsync();
}
