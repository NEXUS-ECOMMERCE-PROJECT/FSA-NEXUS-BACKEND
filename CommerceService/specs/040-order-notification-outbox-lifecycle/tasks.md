# Tasks: Order Notification Outbox Lifecycle Integration

**Input**: Design documents from `specs/040-order-notification-outbox-lifecycle/`  
**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/)  
**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.  

## Format: `- [ ] [ID] [P?] [Story?] Description with file path`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (`[US1]`, `[US2]`, `[US3]`, `[US4]`, `[US5]`, `[US6]`)
- Exact file paths included in all task descriptions

---

## Phase 1: Setup (Directory & Shared Helpers)

**Purpose**: Project initialization and shared infrastructure for notification notices.

- [X] T001 Create directory `Commerce.Application/Services/Order/NotificationNotices/` and implement deterministic `sourceEventId` generator helper in `Commerce.Application/Services/Order/NotificationNotices/NotificationEventIdGenerator.cs`
- [X] T002 Ensure `CommerceNotificationOptions` in `Commerce.Api/Workers/NotificationOutboxWorker.cs` correctly loads BaseUrl, Enabled, and DefaultServiceUserId

---

## Phase 2: Foundational (Notification Outbox Worker Pipeline)

**Purpose**: Core outbox dispatch worker infrastructure that MUST be in place before new event kinds can be delivered.

- [X] T003 [P] Update `NotificationOutboxWorker.cs` in `Commerce.Api/Workers/NotificationOutboxWorker.cs` to support dispatching all 7 new kinds (`order-decisions`, `order-payment-timeouts`, `order-buyer-cancellations`, `shipment-events`, `order-refunds`, `order-completions`, `order-settlements`)
- [X] T004 [P] Update `NotificationOutboxWorker.CompleteAsync` in `Commerce.Api/Workers/NotificationOutboxWorker.cs` to resolve `ShopId` fallback for `AwaitingData` rows and enforce UTC ISO 8601 timestamp serialization (`"yyyy-MM-ddTHH:mm:ssZ"`)

**Checkpoint**: Foundation ready - Worker can send all 7 kinds. User story implementation can now begin.

---

## Phase 3: User Story 1 - Thông báo Shop Từ chối & Quá hạn 24h Duyệt đơn (Priority: P1) 🎯 MVP

**Goal**: As a buyer and seller on a paid sub-order, receive immediate notifications when the seller rejects the sub-order or when 24 hours elapse without seller confirmation.

**Independent Test**: Reject a paid sub-order or trigger overdue sweep, verify `NotificationOutbox` has `order-decisions` with `outcome = "Rejected"` or `outcome = "AcceptanceTimedOut"`, `orderStatus = "Cancelled"`, reason, and UTC timestamps.

### Tests for User Story 1
- [X] T005 [P] [US1] Create automated unit tests for `order-decisions` (`Rejected` and `AcceptanceTimedOut` outcomes) in `tests/Commerce.UnitTests/Application/OrderNotificationLifecycleTests.cs`

### Implementation for User Story 1
- [X] T006 [P] [US1] Implement `OrderDecisionNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderDecisionNotices.cs` supporting `EnqueueRejected` and `EnqueueAcceptanceTimedOut`
- [X] T007 [US1] Call `OrderDecisionNotices.EnqueueRejected` in `OrderService.ExecuteSellerRejectSubOrderAsync` in `Commerce.Application/Services/Order/OrderService.cs`
- [X] T008 [US1] Extend `PaymentTimeoutWorker.ProcessExpiredOrdersAsync` in `Commerce.Api/Workers/PaymentTimeoutWorker.cs` to sweep regular `SubOrders` where `Status == SubOrderStatus.Paid && SellerRespondDeadlineAt < now`, auto-cancel, release stock, refund wallet, and call `OrderDecisionNotices.EnqueueAcceptanceTimedOut`

**Checkpoint**: User Story 1 is fully functional and independently testable. Shop rejection and 24h timeout notifications are queued and dispatched.

---

## Phase 4: User Story 2 - Hủy đơn bởi Buyer & Quá hạn Thanh toán (Priority: P1) 🎯 MVP

**Goal**: As a buyer or seller, receive notifications when the buyer cancels an unconfirmed sub-order, or when the payment window expires for a pending master order.

**Independent Test**: Cancel an unconfirmed sub-order as buyer, or sweep an overdue pending-payment order, verify `NotificationOutbox` contains `order-buyer-cancellations` or `order-payment-timeouts`.

### Tests for User Story 2
- [X] T009 [P] [US2] Create automated unit tests for `order-buyer-cancellations` and `order-payment-timeouts` in `tests/Commerce.UnitTests/Application/OrderNotificationLifecycleTests.cs`

### Implementation for User Story 2
- [X] T010 [P] [US2] Implement `OrderBuyerCancellationNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderBuyerCancellationNotices.cs`
- [X] T011 [P] [US2] Implement `OrderPaymentTimeoutNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderPaymentTimeoutNotices.cs`
- [X] T012 [US2] Call `OrderBuyerCancellationNotices.Enqueue` in `OrderService.CancelSubOrderAsync` in `Commerce.Application/Services/Order/OrderService.cs`
- [X] T013 [US2] Call `OrderPaymentTimeoutNotices.Enqueue` in `PaymentTimeoutWorker.ProcessExpiredOrdersAsync` in `Commerce.Api/Workers/PaymentTimeoutWorker.cs` and `OrderService.ExpireOrderIfOverdueAsync` in `Commerce.Application/Services/Order/OrderService.cs`

**Checkpoint**: User Story 2 is complete. Buyer cancellations and payment timeout notifications are queued and dispatched.

---

## Phase 5: User Story 3 - Tiến độ Vận chuyển GHN (Priority: P2)

**Goal**: As a buyer and seller tracking a parcel, receive notifications whenever GHN delivery status changes across 9 standard states.

**Independent Test**: Ingest webhook `POST /api/v1/sub-orders/{id}/delivery-status`, verify `NotificationOutbox` contains `shipment-events` with carrier `"GHN"`, mapped status, tracking code, and incremented `sourceVersion`.

### Tests for User Story 3
- [X] T014 [P] [US3] Create automated unit tests for `shipment-events` with 9 valid carrier statuses in `tests/Commerce.UnitTests/Application/OrderNotificationLifecycleTests.cs`

### Implementation for User Story 3
- [X] T015 [P] [US3] Implement `ShipmentEventNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/ShipmentEventNotices.cs` with status normalization, fallback reason for failed/returning, and `sourceVersion` tracking
- [X] T016 [US3] Call `ShipmentEventNotices.Enqueue` in `OrderService.UpdateSubOrderDeliveryStatusAsync` in `Commerce.Application/Services/Order/OrderService.cs`

**Checkpoint**: User Story 3 is complete. Courier delivery progression is reliably queued and notified.

---

## Phase 6: User Story 4 - Hoàn tiền Đơn hàng Thành công (Priority: P2)

**Goal**: As a buyer waiting for a refund, receive immediate confirmation when funds have been credited back to the wallet.

**Independent Test**: Complete a wallet refund via `RefundOutcome.ApplyAsync`, verify `NotificationOutbox` contains `order-refunds` with `refundAmount`, `currency: "VND"`, and `refundReason`.

### Tests for User Story 4
- [X] T017 [P] [US4] Create automated unit tests for `order-refunds` upon successful wallet refund in `tests/Commerce.UnitTests/Application/OrderNotificationLifecycleTests.cs`

### Implementation for User Story 4
- [X] T018 [P] [US4] Implement `OrderRefundNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderRefundNotices.cs`
- [X] T019 [US4] Call `OrderRefundNotices.Enqueue` in `RefundOutcome.ApplyAsync` in `Commerce.Application/Services/Order/RefundOutcome.cs`

**Checkpoint**: User Story 4 is complete. Successful wallet refunds automatically trigger refund notifications.

---

## Phase 7: User Story 5 - Hoàn tất Đơn hàng và Quyết toán Ví Người bán (Priority: P2)

**Goal**: As a buyer and seller, receive completion notification when an order finishes, and receive payout settlement notification when seller receive amount is credited to wallet.

**Independent Test**: Confirm receipt via `BuyerConfirmSubOrderReceiptAsync` or worker auto-complete, verify `NotificationOutbox` contains `order-completions` and `order-settlements`.

### Tests for User Story 5
- [X] T020 [P] [US5] Create automated unit tests for `order-completions` and `order-settlements` in `tests/Commerce.UnitTests/Application/OrderNotificationLifecycleTests.cs`

### Implementation for User Story 5
- [X] T021 [P] [US5] Implement `OrderCompletionNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderCompletionNotices.cs`
- [X] T022 [P] [US5] Implement `OrderSettlementNotices.cs` in `Commerce.Application/Services/Order/NotificationNotices/OrderSettlementNotices.cs`
- [X] T023 [US5] Call `OrderCompletionNotices.Enqueue` and `OrderSettlementNotices.Enqueue` in `OrderService.BuyerConfirmSubOrderReceiptAsync` in `Commerce.Application/Services/Order/OrderService.cs`
- [X] T024 [US5] Call `OrderCompletionNotices.Enqueue` and `OrderSettlementNotices.Enqueue` in `PaymentTimeoutWorker.ProcessExpiredOrdersAsync` (delivered auto-complete block) in `Commerce.Api/Workers/PaymentTimeoutWorker.cs`

**Checkpoint**: User Story 5 is complete. Order completion and seller escrow settlement notifications are fully functional.

---

## Phase 8: User Story 6 - Đảm bảo Giao thức Outbox Worker Gửi Tin Chuẩn Xác (Priority: P1) 🎯 MVP

**Goal**: Deliver queued notifications over HTTP REST S2S to NotificationService (`:8007`) with required headers, idempotency keys, ISO 8601 timestamps, and exponential backoff.

**Independent Test**: Execute `NotificationOutboxWorker.RunOnceAsync`, verify outbound HTTP requests contain exact headers, correct URL path, and transition status to `Sent` upon 200 OK.

### Tests for User Story 6
- [X] T025 [P] [US6] Add parity unit tests in `tests/Commerce.UnitTests/Application/NotificationOutboxWorkerTests.cs` verifying HTTP dispatch of the 7 new kinds with required headers and payload serialization

---

## Phase 9: Polish & Cross-Cutting Concerns

**Purpose**: Compiler validation, full test suite verification, and quickstart validation.

- [X] T026 [P] Verify release compilation with zero warnings and zero errors via `dotnet build Commerce.sln -c Release`
- [X] T027 Run full automated test suite via `dotnet test Commerce.sln -c Release`
- [X] T028 Validate end-to-end scenarios against `specs/040-order-notification-outbox-lifecycle/quickstart.md`

---

## Dependencies & Execution Order

### Phase Dependencies
- **Setup (Phase 1)**: Can start immediately.
- **Foundational (Phase 2)**: Depends on Setup completion — BLOCKS all user stories.
- **User Stories (Phases 3-8)**: Depend on Foundational phase completion.
  - Can proceed sequentially (P1 MVP first: US1, US2, US6 $\rightarrow$ P2: US3, US4, US5) or in parallel.
- **Polish (Phase 9)**: Depends on all user stories being complete.

### Parallel Opportunities
- T003 & T004 in Phase 2 can run in parallel.
- All notice helper creation tasks marked `[P]` (T006, T010, T011, T015, T018, T021, T022) can run in parallel.
- All test tasks marked `[P]` (T005, T009, T014, T017, T020, T025) can run in parallel before or alongside implementation.

---

## Implementation Strategy: MVP First

1. **Step 1**: Phase 1 (Setup) + Phase 2 (Foundational Worker)
2. **Step 2 (MVP)**: Phase 3 (US1: Seller Reject & 24h Timeout) + Phase 4 (US2: Buyer Cancel & Payment Timeout) + Phase 8 (US6: Worker Dispatch Verification)
3. **Step 3 (Full Delivery)**: Phase 5 (US3: Carrier GHN) + Phase 6 (US4: Refund) + Phase 7 (US5: Completion & Settlement)
4. **Step 4**: Phase 9 (Polish, full build & test pass)
