# Payment System Design

以 .NET 10、ASP.NET Core、MediatR、EF Core 與 SQL Server 實作收單、退款、撥款與跨境付款。金額採最小貨幣單位。PSP、銀行、匯率、篩查與通知都是替身，只使用合成資料。

建議從 [架構與資料模型](project-guide.html) 開始，依序閱讀 [請款](src/PaymentSystem.Api/Features/Commands/CapturePayment/CapturePaymentHandler.cs)、[授權復原](src/PaymentSystem.Api/Features/Commands/AuthorizePayment/AuthorizePaymentHandler.cs) 與 [SQL Server 整合測試](src/PaymentSystem.Tests/Infrastructure/ScopedIdempotencySqlTests.cs)。

## 三分鐘看一次並行請款

兩個請求帶不同的 Idempotency-Key，同時請款同一筆已授權付款。兩把鍵都能登記，最後靠付款的 RowVersion 判定誰能寫入。

1. [測試如何製造競爭](src/PaymentSystem.Tests/Infrastructure/ScopedIdempotencySqlTests.cs) — 搜尋 `ConcurrentCaptureDifferentKeys`。兩個 DbContext 在提交前會合。
2. [衝突後怎麼收尾](src/PaymentSystem.Api/Features/Commands/CapturePayment/CapturePaymentHandler.cs) — 失敗交易回滾，撤掉待寫分錄和通知，重讀付款。若對方已完成，回傳相同業務結果。
3. [為何要複製分錄集合](src/PaymentSystem.Infrastructure/Persistence/Repositories/EfLedgerRepository.cs) — EF 解除追蹤時會修改導覽集合。遍歷快照才能安全撤掉每筆分錄。

測試核對兩筆完成的請求紀錄、單一帳務交易、四筆分錄和一筆 Outbox。此案例手續費為零，含 PSP 成本後，借貸各為 10,250 個最小單位。它驗證本地入帳，不涵蓋外部收單行的實際請款。

## 驗證快照

.NET 10 Release 與 SQL Server 2022 Developer 的隔離測試共 324 項通過，包括 13 項 SQL 整合測試。未設定 `PAYMENT_TEST_SQL` 時會略過這 13 項。這是單次執行結果，未量測生產吞吐量。專案透過 AI 協作開發。原始碼註解中的舊設計編號對應開發歷程，公開版收錄的設計決策見 [ADR-012](design/decisions/ADR-012-scoped-idempotency.md)。

只想跑一般測試時，安裝 .NET 10 SDK 後從儲存庫根目錄執行下列指令，無須啟動 SQL Server 或 Redis。

```bash
dotnet test src/PaymentSystem.slnx -c Release --filter 'FullyQualifiedName!~ScopedIdempotencySqlTests'
```

## 架構

```mermaid
flowchart LR
  C[Client] --> A[API / Actor / scoped gate]
  A --> H[MediatR Handler]
  H --> D["Domain: state / Money / Ledger"]
  H --> P[PSP / bank stub]
  P --> H
  H --> S[Local PSP spool]
  H --> DB[("SQL Server · Payment / Ledger / Idempotency / Outbox")]
  J[Quartz jobs] --> S
  J --> DB
  J --> O[Merchant webhook stub]
```

```mermaid
sequenceDiagram
  participant A as API
  participant H as Capture Handler
  participant D as Domain
  participant DB as SQL Server
  participant J as Outbox job
  A->>H: owner-checked scoped key + PaymentPublicId
  H->>DB: read scoped request log
  alt completed and hash matches
    DB-->>H: replay
  else new request
    H->>DB: commit unique reservation separately
    H->>D: transition Authorized to Captured
    H->>D: positive balanced ledger
    H->>DB: final transaction: Payment + Ledger + Outbox + completion + audit
    alt committed
      DB-->>H: success
      J->>DB: deliver later
    else RowVersion conflict / failure
      DB-->>H: rollback
      H->>DB: reload or fail, reservation remains for recovery
    end
  end
```

## 本機執行

使用 .NET 10 SDK、SQL Server 2022、Bash、OpenSSL 與 curl。以下指令從專案根目錄開始，使用同一個 shell。請先將環境變數 `ConnectionStrings__PaymentSystemDb` 指向專用的空白測試資料庫。EF 工具及 API 共用這個變數。勿使用正式帳密或將連線字串存進版本控制。

```bash
cd src
dotnet restore PaymentSystem.slnx
dotnet build PaymentSystem.slnx --no-restore
dotnet test PaymentSystem.slnx --no-build --filter 'FullyQualifiedName!~ScopedIdempotencySqlTests'
# 若尚未安裝 dotnet-ef
dotnet tool install --global dotnet-ef --version 10.0.0
(cd PaymentSystem.Infrastructure && dotnet ef database update)
```

在上述測試庫執行一次。重複執行範例前請使用乾淨的測試資料與新的操作識別碼。

```sql
INSERT INTO Merchants (PublicId, Name, PayoutsBlocked)
VALUES ('11111111-1111-4111-8111-111111111111', N'Demo merchant', 0);
```

啟動本機 API。每個商家都有獨立的 Demo 密鑰，維運密鑰另行產生。兩者皆須至少 32 字元。未設定有效密鑰時，商家與維運端點拒絕存取。只有 PSP 回呼使用獨立的驗簽流程。Redis 為選用，未設定時使用單機閘門。

```bash
M=11111111-1111-4111-8111-111111111111
MK=$(openssl rand -hex 32)
OK=$(openssl rand -hex 32)
BASE=http://127.0.0.1:5051
export Payments__SpoolPath="$PWD/.local/psp-spool"
env "Demo__MerchantKeys__${M}=$MK" "Demo__OperatorKey=$OK" \
  dotnet run --no-build --project PaymentSystem.Api --no-launch-profile --urls "$BASE" &
API_PID=$!
```

## 請求示範

等 API 開始監聽再執行。授權接受大寫 TWD、USD、JPY。範例以 TWD 最小單位請款 10,000、退款 4,000。跨操作可共用相同 key。相同操作重試要保留原本的 key 及內容。

```bash
merchant=(-H "X-Demo-Key: $MK" -H "X-Actor-Type: Merchant" -H "X-Actor-Id: $M")
post=(-H "Content-Type: application/json" -H "Idempotency-Key: demo-1")
curl -fsS "$BASE/payments" "${merchant[@]}" "${post[@]}" \
  -d "{\"merchantPublicId\":\"$M\",\"amountMinorUnit\":10000,\"currency\":\"TWD\",\"feeAmountMinorUnit\":0}"
# 將上一步回應的 paymentId 貼入
P='<paymentId>'
for i in 1 2; do
  curl -fsS -X POST "$BASE/payments/$P/capture" "${merchant[@]}" "${post[@]}"
done
curl -fsS "$BASE/refunds/payments/$P" "${merchant[@]}" "${post[@]}" \
  -d '{"amountMinorUnit":4000,"currency":"TWD"}'
R='<refundId>'
curl -fsS "$BASE/refunds/$R/complete" -H "Content-Type: application/json" \
  -H "X-Demo-Key: $OK" -H "X-Actor-Type: Operator" -H "X-Actor-Id: demo-operator" \
  -H "X-Actor-Note: synthetic-test" -d '{"succeeded":true}'
curl -fsS "$BASE/payments/$P" "${merchant[@]}"
```

預期：Authorized → Captured，重送仍成功；退款 Pending → Succeeded，原付款可退額度減 4,000。請款分錄（TWD 最小單位）：

| 科目 | 借 | 貸 |
|---|---:|---:|
| psp-clearing-account | 10000 | 250 |
| merchant-payable | 0 | 10000 |
| psp-processing-cost | 250 | 0 |

退款借商家應付 4,000、貸 PSP 清算 4,000。非零平台費 300 時，請款貸商家 9,700、貸平台 300；退款政策不退手續費。表格的 0 代表沒有該方向分錄，DB 不記零額列。

```sql
SELECT Status, AmountMinorUnit, FeeAmountMinorUnit, AmountRefundedMinorUnit FROM Payments;
SELECT t.SourceType, e.AccountId, e.Direction, e.AmountMinorUnit, e.Currency
FROM LedgerTransactions t JOIN LedgerEntries e ON e.TransactionId=t.Id ORDER BY t.Id,e.Id;
SELECT EventType, COUNT(*) AS Events FROM OutboxMessages GROUP BY EventType;
SELECT MerchantId, Operation, Status FROM IdempotencyRecords;
```

## SQL Server 整合測試

在 src 目錄執行。只用隔離 SQL Server。測試帳號需有建立、刪除測試庫的權限。測試產生獨立的 PaymentReview_ 隨機資料庫，結束後清除。未設定連線時會略過 SQL 測試。

```bash
export PAYMENT_TEST_SQL="$ConnectionStrings__PaymentSystemDb"
dotnet test PaymentSystem.slnx --filter 'FullyQualifiedName~ScopedIdempotencySqlTests'
if [ -n "${API_PID:-}" ]; then kill "$API_PID"; fi
unset MK OK PAYMENT_TEST_SQL
```

## 故障與限制

- 授權先持久化 OutcomeUnknown，首次才送出授權。回應遺失時請保留原 key。重試僅接受相符的暫存或 PSP 查證結果，沒有證據回 503。不同金額重用同鍵回 422。授權鍵不隨一般 24 小時 TTL 釋放，新的付款必須使用新鍵。
- PSP 替身只在單一程序保存查詢資料。若程序重啟且缺少暫存，未決交易保留待人工對帳。資料庫還原、商家改鍵、跨節點共用儲存及實際 PSP 契約仍需另外處理。
- 商家只能存取自己的付款、退款申請、撥款申請、事件與跨境建立入口。後續跨境操作、退款完成及撥款確認限維運。示範密鑰僅供本機測試，不提供正式身分管理。
- Outbox 採至少一次投遞，消費端按 EventId 去重。AML 對相同 EventId 回放，來源未提供順序版本，不能解決不同事件亂序送達。
- 跨境轉出逾時時保留 OutcomeUnknown，使用 BankReference 核對。確認未送出才能重試。
- [冪等、交易與升級決策](design/decisions/ADR-012-scoped-idempotency.md) 說明舊資料隔離與不可直接降版的原因。
