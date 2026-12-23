using Microsoft.AspNetCore.Mvc;

using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Ledger;

namespace PaymentSystem.Api.Middleware;

/// <summary>
/// 把領域/應用層的例外翻譯成對外的 HTTP 語意，Controller 不必各自 try-catch。
/// </summary>
public class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (RequestInProgressException ex)
        {
            // 前一次同 key 的請求還沒做完：不能回成功（可能沒做），也不能重做（可能做了）。
            await WriteProblem(context, StatusCodes.Status409Conflict, "請求處理中", ex.Message);
        }
        catch (IdempotencyKeyReusedException ex)
        {
            // 同一個 key 被拿去送不同參數的請求（ADR-003：擋掉，要求換新 key）。
            await WriteProblem(context, StatusCodes.Status422UnprocessableEntity, "Idempotency-Key 已被用過", ex.Message);
        }
        catch (PaymentResultUnknownException ex)
        {
            // 付款的最終結果確認中（PSP 已回應、資料庫寫入失敗）：503＋Retry-After，**不是泛用 500**。
            // 500 在商家眼中就是失敗，他可能換新 key 建新訂單而重複扣款；這裡明確告訴他別重建、用同一把 key 稍後再試。
            context.Response.Headers.RetryAfter = PaymentResultUnknownException.RetryAfterSeconds.ToString();
            await WriteProblem(context, StatusCodes.Status503ServiceUnavailable, "付款結果確認中", ex.Message);
        }
        catch (ActorNotSetException ex)
        {
            // 寫入受稽核的狀態變更，但入口沒有帶操作者（design/08-audit-trail.md）：當場失敗，不悄悄記成 unknown。
            await WriteProblem(context, StatusCodes.Status401Unauthorized, "缺少操作者", ex.Message);
        }
        catch (UnbalancedLedgerTransactionException ex)
        {
            // 借貸不平＝我們自己算錯，不是客戶端的錯，所以是 500 而不是 4xx。
            logger.LogError(ex, "產生了不平的分錄，這是程式錯誤");
            await WriteProblem(context, StatusCodes.Status500InternalServerError, "記帳失敗", "系統內部錯誤");
        }
    }

    private static Task WriteProblem(HttpContext context, int statusCode, string title, string detail)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
        });
    }
}
