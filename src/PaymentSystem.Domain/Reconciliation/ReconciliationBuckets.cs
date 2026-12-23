using System.Text;

namespace PaymentSystem.Domain.Reconciliation;

/// <summary>
/// 對帳批次的 hash 分桶（2026-10-21，design/07-reconciliation-scale.md 決策 C）。
/// 分桶鍵＝<c>PspTransactionId</c>——**我方 Payment 與 PSP 報表行共有、也是對帳 join key 的欄位**，
/// 所以同一筆交易在兩邊必落同一桶，單一桶內「我方有／報表有」兩個方向都能獨立判斷，不必等其他桶。
/// 雜湊用 FNV-1a 32 位元（<b>不用 <c>string.GetHashCode()</c></b>：它每個進程都不同，跨進程／跨次執行不穩定，
/// 存進資料庫的 bucket 欄位就對不上了）。
/// </summary>
public static class ReconciliationBuckets
{
    /// <summary>桶數固定（設計卡取 64）。改這個數字＝所有既有 Payment 的 bucket 欄位都要重算，視為昂貴變更。</summary>
    public const int Count = 64;

    public static int For(string pspTransactionId)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(pspTransactionId))
            {
                hash ^= b;
                hash *= 16777619;
            }

            return (int)(hash % Count);
        }
    }
}
