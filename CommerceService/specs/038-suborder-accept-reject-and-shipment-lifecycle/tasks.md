# Tasks: SubOrder Direct Accept/Reject API & Shipment Lifecycle Hardening

**Input**: Design documents from `/specs/038-suborder-accept-reject-and-shipment-lifecycle/`  
**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/sub-orders-accept-reject-api.yaml`  
**Branch**: `038-suborder-accept-reject-and-shipment-lifecycle`  

---

## Phase 1: Setup & Contract Alignment

**Purpose**: Verify dependencies and align request/response contracts for direct sub-order handling.

- [x] T001 [P] Ensure `SellerAcceptOrderRequest` and `SellerRejectOrderRequest` in `Commerce.Application/Services/Order/OrderRequests.cs` have optional `SubOrderId = default` to allow cleaner payload when `subOrderId` is in the URL route.
- [x] T002 [P] Verify `SellerAcceptOrderResponse` and define `SellerRejectOrderResponse` in `Commerce.Application/Services/Order/OrderResponses.cs` as pure typed DTOs.
- [x] T003 Update `IOrderService.cs` in `Commerce.Application/Services/Order/IOrderService.cs` with direct method signatures: `SellerAcceptSubOrderDirectAsync` and `SellerRejectSubOrderDirectAsync`.

---

## Phase 2: Foundational (Query Resolution & Resilient Lookup)

**Purpose**: Core resolution logic in `OrderService` supporting direct `subOrderId` lookups without brittle `s.OrderId == orderId` checks.

- [x] T004 Implement unified sub-order lookup helper in `Commerce.Application/Services/Order/OrderService.cs` that resolves sub-order by `subOrderId` directly while validating `SellerId` ownership and tenant isolation.

**Checkpoint**: Foundation ready - direct Accept/Reject execution can proceed.

---

## Phase 3: User Story 1 - Direct SubOrder Accept & GHN Shipment Creation (Priority: P1) 🎯 MVP

**Goal**: Seller on `/seller/orders/{subOrderId}` can click "Chấp nhận đơn", successfully transition status to `Confirmed`, record audit history in DB, and trigger GHN carrier shipment creation.

**Independent Test**:
Call `POST /api/v1/sub-orders/{subOrderId}/accept` with seller JWT and `{ "pickShiftId": 2 }`. Verify HTTP 200 OK, `Status == Confirmed`, `SellerAcceptedAt != null`, and `TrackingCode` populated.

### Tests for User Story 1
- [x] T005 [P] [US1] Add unit test `SellerAcceptSubOrderDirect_ShouldConfirmAndPersistTracking_WhenValid` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.
- [x] T006 [P] [US1] Add unit test `SellerAcceptSubOrderDirect_ShouldThrowForbidden_WhenUserIsNotSeller` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.
- [x] T007 [P] [US1] Add unit test `SellerAcceptSubOrderDirect_ShouldThrowInvalidStatus_WhenOrderAlreadyShippedOrCancelled` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.

### Implementation for User Story 1
- [x] T008 [US1] Implement `SellerAcceptSubOrderDirectAsync` in `Commerce.Application/Services/Order/OrderService.cs` (transitions status to `Confirmed`, records `OrderStatusHistory`, calls `_fulfillmentClient.CreateShipmentAsync`, checks existing shipment via `GetShipmentByOrderIdAsync`).
- [x] T009 [US1] Expose `[HttpPost("/api/v1/sub-orders/{subOrderId:guid}/accept")]` in `Commerce.Api/Controllers/Public/OrdersController.cs` returning `SellerAcceptOrderResponse`.

**Checkpoint**: User Story 1 MVP fully operational and testable independently.

---

## Phase 4: User Story 2 - Direct SubOrder Reject & Stock/Wallet Compensation (Priority: P1)

**Goal**: Seller on `/seller/orders/{subOrderId}` can click "Từ chối đơn", transition status to `Cancelled`, restore reserved stock, and initiate wallet refund for paid orders.

**Independent Test**:
Call `POST /api/v1/sub-orders/{subOrderId}/reject` with `{ "reasonCode": "OutOfStock" }`. Verify HTTP 200 OK, `Status == Cancelled`, and stock release triggered.

### Tests for User Story 2
- [x] T010 [P] [US2] Add unit test `SellerRejectSubOrderDirect_ShouldCancelAndReleaseStock_WhenValid` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.
- [x] T011 [P] [US2] Add unit test `SellerRejectSubOrderDirect_ShouldRefundWallet_WhenOrderWasPaidByWallet` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.

### Implementation for User Story 2
- [x] T012 [US2] Implement `SellerRejectSubOrderDirectAsync` in `Commerce.Application/Services/Order/OrderService.cs` (cancels sub-order, records `OrderCancellation`, releases inventory via `ReleaseStockAsync`, refunds wallet if paid).
- [x] T013 [US2] Expose `[HttpPost("/api/v1/sub-orders/{subOrderId:guid}/reject")]` in `Commerce.Api/Controllers/Public/OrdersController.cs`.

**Checkpoint**: User Story 2 fully functional and testable independently.

---

## Phase 5: User Story 3 - Backward Compatibility for Master Order Routes (Priority: P2)

**Goal**: Ensure existing callers using `POST /api/v1/orders/{orderId}/accept` and `.../reject` continue to function without breaking changes.

**Independent Test**:
Call `POST /api/v1/orders/{orderId}/accept` with `{ "subOrderId": "..." }`. Verify HTTP 200 OK.

- [x] T014 [US3] Enhance legacy `SellerAcceptSubOrderAsync` and `SellerRejectSubOrderAsync` in `Commerce.Application/Services/Order/OrderService.cs` to resolve gracefully whether `{orderId}` is the Master Order ID or the SubOrder ID itself.
- [x] T015 [P] [US3] Add unit test `SellerAcceptOrder_LegacyRoute_ShouldSucceed_WhenPassingSubOrderIdAsOrderId` in `tests/Commerce.UnitTests/Application/OrderLifecycleTests.cs`.

---

## Phase 6: User Story 4 - Retry Shipment Transparency & SubOrder Summary DTO (Priority: P2)

**Goal**: Ensure `ShipmentPendingCreation`, `CarrierCode`, `TrackingCode`, and `LabelPrintUrl` are reliably populated in `SubOrderDetailResponse` and `SubOrderSummaryResponse` so frontend displays the retry button when needed.

- [x] T016 [US4] Verify and ensure mapping of `ShipmentPendingCreation` in `Commerce.Application/Services/Order/OrderService.cs` (`GetSubOrderDetailAsync` and `GetSubOrdersForSellerAsync`).
- [x] T017 [P] [US4] Add unit test in `tests/Commerce.UnitTests/Application/OrderServiceTests.cs` verifying `SubOrderDetailResponse` contains `ShipmentPendingCreation` and `LabelPrintUrl`.

---

## Phase 7: Polish, Verification & Quality Gate

**Purpose**: Ensure zero warnings, 100% test pass rate, and updated API documentation.

- [x] T018 [P] Update API documentation in `docs/api/Orders/POST_ORDERS_ACCEPT.md` and create `docs/api/Orders/POST_SUB_ORDERS_ACCEPT.md` and `POST_SUB_ORDERS_REJECT.md`.
- [x] T019 Run full Release compilation: `dotnet build Commerce.sln -c Release` (assert 0 errors, 0 warnings).
- [x] T020 Run full test suite: `dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release` (assert 100% pass).

---

## Dependencies & Execution Order

### Phase Dependencies
- **Phase 1 (Setup)** $\rightarrow$ **Phase 2 (Foundational)** $\rightarrow$ **Phase 3 (US1: Accept)** & **Phase 4 (US2: Reject)** $\rightarrow$ **Phase 5 (US3: Compatibility)** $\rightarrow$ **Phase 6 (US4: Retry)** $\rightarrow$ **Phase 7 (Verification)**.

### Parallel Opportunities
- T001, T002 can run in parallel.
- Tests T005, T006, T007 can be authored in parallel with T010, T011.
- T018 documentation updates can run in parallel with implementation.
