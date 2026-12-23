using System.Text.Json.Serialization;

namespace PaymentSystem.Domain.CrossBorder;

/// <summary>跨境出款狀態機（design/09-cross-border-payout-diff.md）。終態：Delivered、Refunded。</summary>
public enum CrossBorderTransferStatus
{
    /// <summary>報價已鎖定，錢還沒進來。</summary>
    Quoted,

    /// <summary>9b：固定收到金額、鎖匯過期後差額未補。錢已收、不能轉。</summary>
    AwaitingTopUp,

    /// <summary>9c 階段①完成：錢已收（客戶資金負債已記）、尚未指示轉出。退匯後也回到這裡。</summary>
    FundsReceived,

    /// <summary>9c 階段②完成：已指示轉出（在途款項已記），等供應商確認收到。</summary>
    InTransit,

    /// <summary>故障案例：銀行 timeout，結果未知。不重送、先查詢。</summary>
    OutcomeUnknown,

    /// <summary>9c 階段③完成：供應商確認收到。</summary>
    Delivered,

    /// <summary>9d：制裁／AML 命中。退款路徑在此狀態被擋，只能由法遵決定。</summary>
    ComplianceHold,

    RefundPending,

    Refunded,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransferMode
{
    /// <summary>固定付出：付款方付多少就轉多少，收款方可少收。</summary>
    FixedPay,

    /// <summary>固定收到：收款方必須收到指定金額，不能少轉。</summary>
    FixedReceive,
}

/// <summary>退匯原因碼，決定退匯手續費歸誰（9c：不能一律客戶承擔）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BankReturnReason
{
    BeneficiaryAccountInvalid,
    PlatformDataError,
    BankSideError,
}

public enum FeeBearer
{
    Customer,
    Platform,
}

public enum FundsReceiveOutcome
{
    /// <summary>金額足夠，進入 FundsReceived。</summary>
    Accepted,

    /// <summary>固定收到、鎖匯過期且差額超過容忍帶，進入／留在 AwaitingTopUp。</summary>
    AwaitingTopUp,

    /// <summary>原單已進退款流程，補款不套用回原單：呼叫端要記入帳再自動退回付款人。</summary>
    LateAfterRefund,

    /// <summary>目前狀態不該有入帳（已在途／已送達等），無法歸屬，走人工覆核。</summary>
    Unexpected,
}
