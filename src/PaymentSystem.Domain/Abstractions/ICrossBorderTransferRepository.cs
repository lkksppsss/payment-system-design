using PaymentSystem.Domain.CrossBorder;

namespace PaymentSystem.Domain.Abstractions;

public interface ICrossBorderTransferRepository
{
    CrossBorderTransfer? GetByPublicId(Guid publicId);

    /// <summary>入帳匹配用：銀行入帳通知帶的是送銀行的參考編號。</summary>
    CrossBorderTransfer? GetByBankReference(string bankReference);

    void Add(CrossBorderTransfer transfer);

    void Save(CrossBorderTransfer transfer);

    void Discard(CrossBorderTransfer transfer);

    Task ReloadAsync(CrossBorderTransfer transfer);
}
