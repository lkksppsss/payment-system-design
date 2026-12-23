using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PaymentSystem.Api.Controllers;
using PaymentSystem.Api.Idempotency;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Idempotency;

namespace PaymentSystem.Api.Filters;

/// <summary>快速閘門與 DB 使用同一個商家／操作／key 範圍。身分由 ActorMiddleware 驗證。</summary>
public class IdempotentAttribute(string operation) : ActionFilterAttribute
{
    public const string HeaderName = "Idempotency-Key";
    public const string MerchantScopeItem = "IdempotencyMerchantId";
    public int LockSeconds { get; set; } = 30;

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        string? key = http.Request.Headers[HeaderName];
        if (http.Request.Headers[HeaderName].Count != 1 || !IdempotencyScope.IsValidKey(key))
        {
            context.Result = new BadRequestObjectResult("Invalid Idempotency-Key");
            return;
        }

        var services = http.RequestServices;
        var actor = services.GetRequiredService<IActorContext>().Current;
        var merchants = services.GetRequiredService<IMerchantRepository>();
        long? actorMerchant = actor.Type == ActorType.Merchant && Guid.TryParse(actor.Id, out var actorId)
            ? merchants.GetByPublicId(actorId)?.Id : null;
        long? target = operation switch
        {
            IdempotencyOperations.Authorize => context.ActionArguments.Values.OfType<AuthorizePaymentRequest>()
                .Select(r => merchants.GetByPublicId(r.MerchantPublicId)?.Id).SingleOrDefault(),
            IdempotencyOperations.Payout => context.ActionArguments.Values.OfType<CreatePayoutRequestRequest>()
                .Select(r => merchants.GetByPublicId(r.MerchantPublicId)?.Id).SingleOrDefault(),
            IdempotencyOperations.Capture or IdempotencyOperations.Void or IdempotencyOperations.Refund =>
                context.ActionArguments.Values.OfType<Guid>()
                    .Select(id => services.GetRequiredService<IPaymentRepository>().GetByPublicId(id)?.MerchantId).SingleOrDefault(),
            IdempotencyOperations.CrossBorderCreate => actorMerchant,
            _ => throw new InvalidOperationException("Unknown idempotent operation")
        };
        if (target is null || (actor.Type == ActorType.Merchant && actorMerchant != target))
        {
            context.Result = new NotFoundResult();
            return;
        }
        http.Items[MerchantScopeItem] = target.Value;
        var scope = new IdempotencyScope(target.Value, operation, key!);
        var gate = services.GetRequiredService<IIdempotencyFastGate>();
        var owner = Guid.NewGuid().ToString("N");
        if (!gate.TryAcquire(scope.StorageKey, owner, TimeSpan.FromSeconds(LockSeconds)))
            throw new RequestInProgressException(key!);
        try { await next(); }
        finally { gate.Release(scope.StorageKey, owner); }
    }
}
