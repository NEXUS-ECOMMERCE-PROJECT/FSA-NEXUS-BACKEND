# Wallet → Notification Handoff & Verification Report: Stripe Wallet Top-up Success

**Status:** Implemented & Verified (WalletService unit/integration tests passing)  
**Date:** 2026-12-01  
**Direction:** `WalletService` → `NotificationService`  
**Endpoint:** `POST /api/v1/notifications/wallet-topups`

---

## 1. Executive Summary

`WalletService` has completed the implementation of the **Stripe Wallet Top-up Success** notification handoff. When a Stripe top-up is verified and settled (`TopupStatus.Success`), `WalletService` atomically queues a notification outbox record in the same database transaction as the wallet credit, dispatches it to `NotificationService` after commit, and retries with exponential backoff if `NotificationService` is temporarily unavailable.

All WalletService-side unit and contract tests pass (**5/5** in `WalletTopupNotificationTests`; **26/26** across all notification and service-key hygiene suites). The integration is ready for joint end-to-end acceptance testing with `NotificationService`, `UserService`, and SMTP.

---

## 2. Outbound REST Contract (What WalletService Sends)

- **Method & Path:** `POST /api/v1/notifications/wallet-topups`
- **Base URL:** Configured via `NOTIFICATION_SERVICE_URL` or `Services:Notification:BaseUrl` (default: `http://localhost:8007/`)
- **Timeout:** Configured via `NOTIFICATION_SERVICE_TIMEOUT_SECONDS` or `Services:Notification:TimeoutSeconds` (valid range: `1–120` seconds; default: `10s`)
- **Headers:**
  - `Content-Type: application/json; charset=utf-8`
  - `X-Internal-Service-Key: <NOTIFICATION_SERVICE_KEY>`
  - **Explicitly omitted:** No `Authorization` header and no `x-user-*` headers are sent.

### Request Payload (Strict JSON, 8 Fields Only)

```json
{
  "sourceEventId": "wallet-topup:11111111-2222-3333-4444-555555555555:succeeded",
  "topupId": "11111111-2222-3333-4444-555555555555",
  "transactionId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
  "recipientUserId": "99999999-8888-7777-6666-555555555555",
  "amount": 10000000,
  "currency": "VND",
  "confirmedAt": "2026-11-27T10:00:00Z",
  "traceId": "optional-trace"
}
```

| Field | Type | WalletService Guarantee |
|---|---|---|
| `sourceEventId` | `string` | Exact format `wallet-topup:{topupId:D}:succeeded` (lowercase hyphenated UUID). Immutable across retries; never derived from Stripe webhook event IDs. |
| `topupId` | `Guid` | `WalletTopup.Id`, unique per top-up. |
| `transactionId` | `Guid` | `WalletTransaction.Id` of the committed `TopupStripe` credit transaction (not Stripe Checkout Session or PaymentIntent ID). |
| `recipientUserId` | `Guid` | `WalletAccount.UserId` of the credited wallet. WalletService does not send email addresses. |
| `amount` | `long` | Integer VND amount truncated from the credited `WalletTopup.Amount`. |
| `currency` | `string` | Fixed `"VND"`. |
| `confirmedAt` | `DateTimeOffset` | UTC timestamp captured at settlement commit (`DateTimeOffset.UtcNow`); preserved identically across retries. |
| `traceId` | `string?` | Optional single-line trace ID (`Activity.Current?.Id`), capped at 100 characters; may refresh on retry. |

---

## 3. Settlement, Outbox, Retry & Error Handling

### 3.1 Triggering & Transaction Boundary
- **Triggered only on `StripeSettlementOutcome.Settled` for `StripePaymentPurpose.Topup`** (invoked from both `ProcessStripeWebhookCommandHandler` and `ReconcilePendingTopupsCommandHandler`).
- **Same DB transaction:** Inside `StripeSettlement.SettleTopup`, WalletService updates wallet balance, sets `WalletTopup.Status = TopupStatus.Success`, inserts the `WalletTransaction` (`Type = TopupStripe`), and inserts an `AuditLog` outbox row (`AuditAction.NotificationQueued`, `EntityName = "WalletTopup"`, `EntityId = topup.Id`) before calling `SaveChangesAsync` and `transaction.CommitAsync`.
- **Excluded outcomes:** No notification is queued or sent for `AlreadySettled`, `DuplicateEvent`, `Pending`, `FinalizedFailure`, `ReconciliationRequired`, or `DirectOrder` settlements.

### 3.2 Post-Commit Dispatch & Outage Recovery
- **Post-commit dispatch:** `NotificationDispatchExtensions.TryDispatchWalletTopupEventAsync` runs **after** `transaction.CommitAsync`. Any HTTP or network failure never rolls back or affects the committed balance/transaction.
- **2xx Success:** Records `AuditAction.NotificationDelivered` (and extracts `notificationId` if present in the response).
- **Transient Failure (5xx, timeout, network error, 401/400):** Records `AuditAction.NotificationDispatchFailed` and leaves the queued event eligible for background retry.
- **Background Retry Worker:** `WithdrawalNotificationRetryWorker` (hosted service registered in `Wallet.Api/Program.cs`) polls every **30 seconds** and calls `WithdrawalNotificationRetry.RetryPendingAsync`:
  - First retry delay: **30 seconds** after queueing.
  - Exponential backoff: **1, 2, 4, 8, 16, 32, 60 minutes** (capped at 60 minutes).
  - Maximum attempts: **8** (after 8 failed attempts, marked `AuditAction.NotificationAbandoned` for operator review).
  - Business payload (`sourceEventId`, `topupId`, `transactionId`, `recipientUserId`, `amount`, `currency`, `confirmedAt`) is preserved byte-for-byte semantically across retries; only `traceId` may be updated.

### 3.3 HTTP `409` Conflict Handling
- When `NotificationService` returns **HTTP `409`** (e.g., `WALLET_TOPUP_CONFLICT` or `CHANNEL_NOT_FOUND`):
  - Logs an error containing `sourceEventId` and `topupId` (no secrets or sensitive payload data).
  - Records `AuditAction.NotificationDispatchFailed` with `ReconciliationRequired = true`.
  - Records `AuditAction.NotificationAbandoned` with `ReconciliationRequired = true` and `StatusCode = 409`.
  - **Stops retrying immediately** and **never modifies `sourceEventId`**.

### 3.4 Log Hygiene
- `NotificationClient` never logs `X-Internal-Service-Key` or outbound request payloads; on HTTP failure it logs only the route, HTTP status code, and a truncated response body (max 500 chars).

---

## 4. Code Inventory

| Component | File |
|---|---|
| Event DTO & client interface | `Wallet.Application/Interfaces/INotificationClient.cs` |
| HTTP client (`POST /api/v1/notifications/wallet-topups`) | `Wallet.Infrastructure/Services/Notification/NotificationClient.cs` |
| DI registration (base URL, service key, timeout) | `Wallet.Infrastructure/DependencyInjection.cs` |
| Settlement outbox queueing & post-commit trigger | `Wallet.Application/Features/Stripe/StripeSettlement.cs` |
| Webhook & reconciliation entry points | `Wallet.Application/Features/Stripe/StripeWebhookProcessing.cs`, `Wallet.Application/Features/Stripe/Commands/ProcessStripeWebhook/ProcessStripeWebhookCommandHandler.cs`, `Wallet.Application/Features/Stripe/Commands/ReconcilePendingTopups/ReconcilePendingTopupsCommandHandler.cs` |
| Outbox queueing, dispatch, 409 handling & audit recording | `Wallet.Application/Common/Extensions/NotificationDispatchExtensions.cs` |
| Retry & exponential backoff logic | `Wallet.Application/Common/Extensions/WithdrawalNotificationRetry.cs` |
| Background retry hosted service | `Wallet.Api/WithdrawalNotificationRetryWorker.cs` (registered in `Wallet.Api/Program.cs`) |
| Unit & contract tests | `Wallet.Tests/WalletTopupNotificationTests.cs` |

---

## 5. Automated Verification Results

Executed against `Wallet.Tests/Wallet.Tests.csproj` (`net8.0`):

1. `WalletTopupNotificationTests` — **5/5 Passed**:
   - `NotificationClient_SendWalletTopupEventAsync_PostsExactContractAndHeaders` — verifies route `/api/v1/notifications/wallet-topups`, `X-Internal-Service-Key`, absence of `Authorization` and `x-user-*`, exact 8 JSON fields, integer `amount`, and `notificationId` parsing.
   - `StripeWebhook_SettledTopup_CreatesOneTransactionAndOneNotification_AndReplaysDoNotDuplicate` — verifies one `TopupStripe` transaction and one notification on settlement; duplicate webhook, alternate Stripe event for same top-up, and reconciliation run do not double-credit or resend.
   - `StripeSettlement_PendingFailureReconciliationAndDirectOrder_DoNotQueueOrSendNotification` — verifies no notification is queued/sent for `Pending`, `FinalizedFailure`, `ReconciliationRequired`, or `DirectOrder`.
   - `NotificationOutageAndRecovery_CommitsMoney_AndRetryDeliversExactSameEventOnce` — verifies money commits during a `503` outage, retry respects backoff, and recovery delivers the exact same business payload once.
   - `NotificationConflict409_MarksReconciliationRequiredAndStopsRetrying_WithoutChangingSourceEventId` — verifies HTTP `409` marks `ReconciliationRequired = true`, abandons retries, and never changes `sourceEventId`.
2. Full notification & key-hygiene regression (`WalletTopupNotificationTests`, `WithdrawalNotificationRetryTests`, `NotificationIntegrationTests`, `ServiceKeyHygieneTests`) — **26/26 Passed (0 Failed, 0 Skipped)**.

---

## 6. Configuration Alignment Checklist (For NotificationService & DevOps)

| Setting | WalletService Env / Config Key | NotificationService Counterpart | Notes |
|---|---|---|---|
| Base URL | `NOTIFICATION_SERVICE_URL` / `Services:Notification:BaseUrl` | NotificationService HTTP base URL (port `8007` in Docker) | Default in Wallet: `http://localhost:8007/` |
| Shared Service Key | `NOTIFICATION_SERVICE_KEY` / `Services:Notification:ServiceKey` | `WalletNotificationAuth:ServiceKey` | Must match identically; minimum **32 bytes**. Inject via environment/secrets in staging & prod. |
| HTTP Timeout | `NOTIFICATION_SERVICE_TIMEOUT_SECONDS` / `Services:Notification:TimeoutSeconds` | N/A | Optional; `1–120` seconds, defaults to `10`. |

---

## 7. Joint End-to-End Acceptance Checklist

To complete final sign-off across `WalletService` + `NotificationService` + `UserService` + SMTP in the integration/Docker environment:

- [ ] Verify `NOTIFICATION_SERVICE_KEY` in `WalletService` matches `WalletNotificationAuth:ServiceKey` (≥ 32 bytes) in `NotificationService`.
- [ ] Verify `NotificationService` Email delivery worker, SMTP credentials, and `UserService` `notification-contacts` resolver are enabled.
- [ ] **Happy path (Stripe Sandbox test card):** Complete a top-up → confirm Wallet balance increases, `WalletTopup.Status = Success`, one `TopupStripe` transaction exists, `NotificationService` returns `200 OK` (`isReplay: false`), exactly one in-app notification appears in the bell, and one email (*"Nạp tiền vào ví thành công"* with amount, time, and transaction ID) reaches the verified mailbox (`Sent`).
- [ ] **Idempotency / replay:** Replay the Stripe webhook (and/or send a second Stripe event for the same top-up) → confirm no double credit and no duplicate in-app/email notification.
- [ ] **Outage & recovery:** Stop `NotificationService`, complete a Stripe Sandbox top-up (verify Wallet still commits `Success` and credits balance), restart `NotificationService` → confirm `WithdrawalNotificationRetryWorker` delivers the queued event within the backoff window and the user receives exactly one in-app notification and one email.
- [ ] **DB isolation:** Run acceptance tests only against dedicated test databases; do not share another service's DB or reset/migrate shared server DBs.
