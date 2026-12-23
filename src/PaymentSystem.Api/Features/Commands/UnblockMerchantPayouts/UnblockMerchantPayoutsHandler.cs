using MediatR;

using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Auditing;
using PaymentSystem.Domain.Merchants;

namespace PaymentSystem.Api.Features.Commands.UnblockMerchantPayouts;

/// <summary>
/// 重新開放商家撥款（design/08-conservation-checks.md：重開一律人工，並留稽核紀錄）。
/// 稽核列由 DbContext 在存檔時寫入：ActorType＝Operator、Note＝維運填的說明（<see cref="Actor"/> 已強制必填）。
/// **這裡不重跑守恆檢查**：等式恢復不代表原因已查明，是否重開是維運的判斷，系統下一輪檢查若仍不成立會再關一次。
/// </summary>
public class UnblockMerchantPayoutsHandler(
    IMerchantRepository merchantRepository,
    IActorContext actorContext,
    IUnitOfWork unitOfWork) : IRequestHandler<UnblockMerchantPayoutsCommand, UnblockMerchantPayoutsResult>
{
    public async Task<UnblockMerchantPayoutsResult> Handle(UnblockMerchantPayoutsCommand request, CancellationToken cancellationToken)
    {
        if (actorContext.Current.Type != ActorType.Operator)
        {
            return new UnblockMerchantPayoutsResult(false, "只有維運操作者能重新開放撥款");
        }

        Merchant? merchant = merchantRepository.GetByPublicId(request.MerchantPublicId);
        if (merchant is null)
        {
            return new UnblockMerchantPayoutsResult(false, "Merchant not found");
        }

        if (!merchant.UnblockPayouts())
        {
            return new UnblockMerchantPayoutsResult(false, "這個商家的撥款目前沒有被關閉");
        }

        await unitOfWork.SaveChangesAsync();
        return new UnblockMerchantPayoutsResult(true, null);
    }
}
