using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Controllers;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;

namespace PaymentSystem.Api.Middleware;

// 本地示範用。每個商家有獨立密鑰，維運使用不同密鑰及固定身分。未設定即拒絕。
public class ActorMiddleware(RequestDelegate next)
{
    public const string TypeHeader = "X-Actor-Type";
    public const string IdHeader = "X-Actor-Id";
    public const string NoteHeader = "X-Actor-Note";

    public async Task InvokeAsync(HttpContext context, IActorContext actorContext, IConfiguration configuration)
    {
        actorContext.CorrelationId = context.TraceIdentifier;
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (action is null || (action.ControllerName == "PspWebhook" && action.ActionName == "Receive"))
        {
            await next(context);
            return;
        }

        var headers = context.Request.Headers;
        string id = headers[IdHeader].ToString();
        string role = headers[TypeHeader].ToString();
        bool merchant = role == "Merchant";
        Guid merchantId = default;
        string? secret = merchant && Guid.TryParseExact(id, "D", out merchantId)
            ? configuration[$"Demo:MerchantKeys:{merchantId:D}"]
            : role == "Operator" && id == "demo-operator" ? configuration["Demo:OperatorKey"] : null;
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret),
                Encoding.UTF8.GetBytes(headers["X-Demo-Key"].ToString())))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        bool merchantAction = (action.ControllerName, action.ActionName) switch
        {
            ("Payments", "Authorize" or "Capture" or "Void" or "Get") => true,
            ("Refunds" or "Payouts" or "CrossBorderTransfers", "Create") => true,
            ("MerchantEvents", "Get") => true,
            _ => false
        };
        if (merchant != merchantAction)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (merchant && action.ActionName == "Get")
        {
            var route = context.Request.RouteValues;
            bool owns;
            if (action.ControllerName == "MerchantEvents")
                owns = Guid.TryParse(route["merchantId"]?.ToString(), out var target) && target == merchantId;
            else
            {
                var owner = context.RequestServices.GetRequiredService<IMerchantRepository>().GetByPublicId(merchantId);
                owns = owner is not null && Guid.TryParse(route["id"]?.ToString(), out var paymentId) &&
                    context.RequestServices.GetRequiredService<IPaymentRepository>().GetByPublicId(paymentId)?.MerchantId == owner.Id;
            }
            if (!owns)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        string? note = merchant ? null : Uri.UnescapeDataString(headers[NoteHeader].ToString());
        if (!merchant && (string.IsNullOrWhiteSpace(note) || note.Length > 200))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        actorContext.Set(new Actor(merchant ? ActorType.Merchant : ActorType.Operator, id, note));
        await next(context);
    }
}
