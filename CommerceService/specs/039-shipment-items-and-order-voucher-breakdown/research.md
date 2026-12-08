# Phase 0 Research: Order Financial Breakdown & Seller Settlement Transparency

**Feature**: `039-shipment-items-and-order-voucher-breakdown`  
**Date**: 2026-11-29  
**Status**: Completed  

---

## 1. Technical Context & Baseline

### 1.1. Existing State in Codebase
- **Entities**:
  - `Order` (`Commerce.Domain/Entities/Order.cs`): Represents the checkout master group containing one or more `SubOrders`. Has `TotalAmount`, `Status`, `BuyerId`, `PaymentDeadlineAt`, `CreatedAt`.
  - `SubOrder` (`Commerce.Domain/Entities/SubOrder.cs`): Represents an individual seller/shop order. Already calculates and stores:
    - `ItemsAmount`: Catalog price sum of items.
    - `ProductDiscountAmount`, `ShopDiscountAmount`, `SystemDiscountAmount`, `DiscountAmount`.
    - `ShippingFeeAmount`: Delivery fee (GHN).
    - `TotalAmount`: Amount paid by buyer for this sub-order.
    - `SellerReceiveAmount`: Net funds credited to seller wallet upon completion.
    - `PlatformFeeAmount`: Commission withheld by platform (typically 5%).
    - `PlatformFeePercent`: Commission rate snapshot at time of checkout (e.g. 5.0).
- **Recent Baseline Merged (Commits `89494f6` & `cc4cf63`)**:
  - `ShipmentTimelineResponse` and `SubOrderShipmentInfo` already contain `Items: List<SubOrderItemResponse>?`.
  - `OrderResponse` and `SubOrderDetailResponse` already contain `AppliedVouchers: List<AppliedVoucherDetail>?`.
  - `SubOrderSummaryResponse` already contains `Items: List<SubOrderItemResponse>?` and `SellerReceiveAmount`.

---

## 2. Design Decisions & Rationale

### Decision 1: Master Order Financial Aggregation Strategy
- **Question**: How should `TotalItemsAmount`, `TotalShippingFeeAmount`, and `TotalDiscountAmount` be derived for `OrderResponse`?
- **Decision**: Compute dynamically in `OrderService.GetOrderDetailAsync` via LINQ aggregation on the already-loaded `order.SubOrders`.
- **Alternatives Considered**:
  - *Alternative A*: Add database columns `total_items_amount`, `total_shipping_fee_amount`, `total_discount_amount` to table `Orders`.
    - *Rejected*: `Order` is a checkout container; `SubOrder` is the source of truth for all seller-specific pricing, discounts, and GHN shipping fees. Persisting redundant sum columns would require database migrations, increase write contention during checkout, and risk data desynchronization if sub-orders are refunded or cancelled independently.
  - *Alternative B (Chosen)*: Compute dynamically in Application layer:
    ```csharp
    var totalItemsAmount = order.SubOrders.Sum(s => s.ItemsAmount);
    var totalShippingFeeAmount = order.SubOrders.Sum(s => s.ShippingFeeAmount);
    var totalDiscountAmount = order.SubOrders.Sum(s => s.ShopDiscountAmount + s.ProductDiscountAmount + s.SystemDiscountAmount);
    ```
    - *Rationale*: Zero database schema migration required. Aggregation of loaded in-memory sub-orders ($N \le 10$ per order) is sub-millisecond ($O(N)$) and guarantees 100% mathematical consistency.
- **Accounting Invariant**:
  $$\text{TotalAmount} = \text{TotalItemsAmount} + \text{TotalShippingFeeAmount} - \text{TotalDiscountAmount}$$

---

### Decision 2: SubOrder Financial Transparency & Payout Clarity
- **Question**: What fields should be exposed on `SubOrderDetailResponse` to resolve the seller portal demo confusion?
- **Decision**: Add `SellerReceiveAmount`, `PlatformFeeAmount`, and `PlatformFeePercent` to `SubOrderDetailResponse`, with default parameters for backward compatibility.
- **Rationale**:
  - The demo defect (*"Sai trầm trọng tính toán tiền đơn hàng" 582k - 180k = 420k*) occurred because Frontend only received `itemsAmount`, `shippingFeeAmount`, `discountAmount`, and `totalAmount`. When a system voucher was applied (subsidized by Nexus platform), frontend attempted to deduce seller payout using buyer payment formulas, making it appear that the shop bore the platform discount.
  - Exposing `SellerReceiveAmount`, `PlatformFeeAmount`, and `PlatformFeePercent` directly from `SubOrder` allows Frontend to cleanly render two separate cards:
    - **Card A (Khách thanh toán)**: `itemsAmount` (600k) + `shippingFeeAmount` (32k) - `discountAmount` (50k) = `totalAmount` (582k).
    - **Card B (Quyết toán cho Shop)**: `itemsAmount` (600k) - `shopDiscountAmount` (0k) - `platformFeeAmount` (30k, 5%) = `sellerReceiveAmount` (570k). Platform voucher (50k) is absorbed by Nexus Escrow and not deducted from the seller.

---

### Decision 3: Backward Compatibility of C# Record Contracts
- **Question**: How to prevent compiler breaks or runtime deserialization failures across existing tests and consumers?
- **Decision**: Provide default parameter values in the record constructors:
  ```csharp
  public sealed record OrderResponse(
      Guid Id,
      string OrderNo,
      Guid BuyerId,
      string Status,
      decimal TotalAmount,
      DateTimeOffset PaymentDeadlineAt,
      DateTimeOffset CreatedAt,
      List<SubOrderDetailResponse> SubOrders,
      List<AppliedVoucherDetail>? AppliedVouchers = null,
      decimal TotalItemsAmount = 0m,
      decimal TotalShippingFeeAmount = 0m,
      decimal TotalDiscountAmount = 0m);

  public sealed record SubOrderDetailResponse(
      ...
      List<AppliedVoucherDetail>? AppliedVouchers = null,
      decimal SellerReceiveAmount = 0m,
      decimal PlatformFeeAmount = 0m,
      decimal? PlatformFeePercent = null);
  ```
- **Rationale**:
  - In C# records, optional parameters with default values retain source-level backward compatibility for any callers that omit them.
  - JSON serialization produces pure camelCase fields (`totalItemsAmount`, `totalShippingFeeAmount`, `totalDiscountAmount`, `sellerReceiveAmount`, `platformFeeAmount`, `platformFeePercent`).
  - Existing unit tests (e.g. `OrderLifecycleTests`, `OrderCheckoutTests`) remain 100% green without requiring test churn.

---

### Decision 4: Platform Fee Default Fallback Hygiene
- **Question**: What fallback value should be used when Redis cache is flushed and database has no `PLATFORM_FEE_PERCENT` record?
- **Decision**: Add `"PlatformFee": { "DefaultPercent": 5.0 }` in `appsettings.json`, and ensure fallback in `OrderService.cs` uses `5.0m` (not 0.0m).
- **Rationale**: Defaulting to standard 5.0% platform commission prevents anomalous 0% calculations during fresh deployments or when cache/DB settings are temporarily uninitialized.

---

## 3. Risks & Mitigations

| Risk | Impact | Likelihood | Mitigation Strategy |
| :--- | :--- | :--- | :--- |
| Old historical orders have `PlatformFeePercent == null` | Low | High | Define `decimal? PlatformFeePercent = null` in DTO so null values serialize cleanly. |
| Negative system discount causing invariant mismatch | Medium | Low | Accounting invariant in `SubOrder.CalculateFinancials` already enforces `TotalAmount == SellerReceiveAmount + (PlatformFeeAmount - SystemDiscountAmount) + ShippingFeeAmount`. Unit tests verify master total calculation. |
| Existing tests breaking due to DTO changes | High | Low | Optional record parameters with `= 0m` and `= null` default values ensure 100% backward compatibility. |
