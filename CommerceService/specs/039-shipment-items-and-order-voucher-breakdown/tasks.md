# Tasks: Order Financial Breakdown & Seller Settlement Transparency

**Input**: Design documents from `specs/039-shipment-items-and-order-voucher-breakdown/`  
**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/)  
**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.  

## Format: `- [ ] [ID] [P?] [Story?] Description with file path`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to ([US1], [US2], [US3])
- Exact file paths included in all task descriptions

---

## Phase 1: Setup (Configuration & Baseline)

**Purpose**: Configuration initialization for standard platform fee defaults.

- [X] T001 Configure default platform fee rate `"PlatformFee": { "DefaultPercent": 5.0 }` in `appsettings.json`

---

## Phase 2: Foundational (DTO Records & Contracts)

**Purpose**: Update application layer DTO records with backward-compatible default parameters. MUST be complete before service mapping or testing.

- [X] T002 [P] Update `OrderResponse` to add `decimal TotalItemsAmount = 0m, decimal TotalShippingFeeAmount = 0m, decimal TotalDiscountAmount = 0m` in `Commerce.Application/Services/Order/OrderResponses.cs`
- [X] T003 [P] Update `SubOrderDetailResponse` to add `decimal SellerReceiveAmount = 0m, decimal PlatformFeeAmount = 0m, decimal? PlatformFeePercent = null` in `Commerce.Application/Services/Order/OrderResponses.cs`

**Checkpoint**: Foundation ready - DTO records updated and backward-compatible. User story implementation can now begin.

---

## Phase 3: User Story 1 - Master Order Financial Breakdown for Buyer (Priority: P1) 🎯 MVP

**Goal**: As a buyer reviewing master order details, I need high-level financial summary properties (`TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount`, `TotalAmount`) so that I have a clear breakdown of my purchase before and after voucher discounts.

**Independent Test**: Call `GetOrderDetailAsync` for an order with multiple sub-orders and vouchers, verify `TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount` match the sum of sub-orders, and verify the accounting invariant $\text{TotalAmount} = \text{TotalItemsAmount} + \text{TotalShippingFeeAmount} - \text{TotalDiscountAmount}$.

### Tests for User Story 1

- [X] T004 [P] [US1] Create automated unit tests for master order financial aggregation and invariant validation in `tests/Commerce.UnitTests/Application/OrderFinancialAggregationTests.cs`

### Implementation for User Story 1

- [X] T005 [US1] Implement master order financial aggregation (`totalItemsAmount = order.SubOrders.Sum(...)`, `totalShippingFeeAmount = order.SubOrders.Sum(...)`, `totalDiscountAmount = order.SubOrders.Sum(...)`) in `OrderService.GetOrderDetailAsync` in `Commerce.Application/Services/Order/OrderService.cs`

**Checkpoint**: User Story 1 is fully functional and independently verifiable. Master order returns complete financial breakdown.

---

## Phase 4: User Story 2 - Seller Settlement Transparency in SubOrderDetail (Priority: P1) 🎯 MVP

**Goal**: As a seller reviewing sub-order details on Seller Portal, I need `SellerReceiveAmount`, `PlatformFeeAmount`, and `PlatformFeePercent` so that the UI renders an unambiguous payout breakdown separate from customer payment, resolving the demo math confusion.

**Independent Test**: Call `GetSubOrderDetailAsync` and `GetOrderDetailAsync`, verify `SellerReceiveAmount`, `PlatformFeeAmount`, and `PlatformFeePercent` match the database entity and confirm that platform-subsidized vouchers do not reduce the seller payout.

### Tests for User Story 2

- [X] T006 [P] [US2] Add unit tests for seller settlement fields and platform voucher subsidy isolation in `tests/Commerce.UnitTests/Application/OrderFinancialAggregationTests.cs`

### Implementation for User Story 2

- [X] T007 [US2] Map `so.SellerReceiveAmount`, `so.PlatformFeeAmount`, and `so.PlatformFeePercent` into `SubOrderDetailResponse` in both `GetOrderDetailAsync` (sub-orders list) and `GetSubOrderDetailAsync` in `Commerce.Application/Services/Order/OrderService.cs`

**Checkpoint**: User Story 2 is fully functional. Both `GET /api/v1/orders/{orderId}` and `GET /api/v1/sub-orders/{subOrderId}` return full seller settlement properties.

---

## Phase 5: User Story 3 - Platform Fee Fallback Hygiene (Priority: P2)

**Goal**: As a system administrator, I need the default platform fee fallback rate to be 5.0% when Redis cache and `SystemSettings` table are unseeded, preventing 0% or anomalous commission calculations.

**Independent Test**: Call `GetActivePlatformMarkupPercentAsync` with cold cache and empty database settings, verify it returns 5.0m.

### Tests for User Story 3

- [X] T008 [P] [US3] Add unit test verifying platform fee fallback rate defaults to 5.0% in `tests/Commerce.UnitTests/Application/OrderFinancialAggregationTests.cs`

### Implementation for User Story 3

- [X] T009 [US3] Update `GetActivePlatformMarkupPercentAsync` fallback return value from `0.0m` to `5.0m` in `Commerce.Application/Services/Order/OrderService.cs`

**Checkpoint**: User Story 3 is complete. Platform fee calculations reliably default to 5.0%.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Regression testing, compiler verification, and quickstart scenario validation across the entire service.

- [X] T010 Verify backward compatibility with existing tests by running full test suite `dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release`
- [X] T011 [P] Verify release compilation with zero warnings and zero errors via `dotnet build Commerce.sln -c Release`
- [X] T012 Validate end-to-end scenarios against `specs/039-shipment-items-and-order-voucher-breakdown/quickstart.md`

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies - can start immediately.
- **Foundational (Phase 2)**: Depends on Phase 1 - BLOCKS all user stories.
- **User Story 1 (Phase 3)**: Depends on Phase 2 (DTO definitions).
- **User Story 2 (Phase 4)**: Depends on Phase 2 (DTO definitions). Can run in parallel with US1.
- **User Story 3 (Phase 5)**: Depends on Phase 1 & 2.
- **Polish (Phase 6)**: Depends on US1, US2, and US3 completion.

### Parallel Opportunities

- T002 and T003 in Phase 2 can run in parallel (same file or separate records).
- T004 (US1 tests), T006 (US2 tests), and T008 (US3 tests) can be drafted together in `OrderFinancialAggregationTests.cs`.
- T005, T007, and T009 touch `Commerce.Application/Services/Order/OrderService.cs` sequentially.
- T010, T011, and T012 run as part of the final verification pass.

---

## Implementation Strategy

### MVP First (User Story 1 & 2)

1. **Step 1**: Complete Setup (T001) & Foundational DTOs (T002, T003).
2. **Step 2**: Implement US1 (T004, T005) $\rightarrow$ Master order financial summary for Buyer is functional.
3. **Step 3**: Implement US2 (T006, T007) $\rightarrow$ Seller settlement transparency is functional (resolves demo math issue).
4. **Step 4**: Implement US3 (T008, T009) $\rightarrow$ Platform fee fallback is robust.
5. **Step 5**: Polish & Verification (T010 - T012) $\rightarrow$ 100% test pass, 0 compiler warnings.
