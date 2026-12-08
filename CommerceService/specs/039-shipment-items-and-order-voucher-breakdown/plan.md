# Implementation Plan: Order Financial Breakdown & Seller Settlement Transparency

**Branch**: `039-shipment-items-and-order-voucher-breakdown` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/039-shipment-items-and-order-voucher-breakdown/spec.md`

---

## Summary

Bổ sung các chỉ số tài chính tổng hợp cấp đơn hàng tổng (`TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount`) vào `OrderResponse` (`GET /api/v1/orders/{orderId}`) cho Buyer, đồng thời bổ sung các chỉ số quyết toán người bán (`SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent`) vào `SubOrderDetailResponse` (`GET /api/v1/sub-orders/{subOrderId}`) cho Seller Portal. Toàn bộ logic tính toán được thực thi tại tầng `Commerce.Application` (`OrderService.cs`), tận dụng các dữ liệu tài chính đã được tính toán và lưu trữ sẵn trong entity `SubOrder` của cơ sở dữ liệu `commerce_db`, không yêu cầu migration DB và bảo đảm tương thích ngược 100%.

---

## Technical Context

**Language/Version**: C# 12 / .NET 8.0  
**Primary Dependencies**: ASP.NET Core 8.0, Microsoft.EntityFrameworkCore 8.0, System.Text.Json  
**Storage**: PostgreSQL (`commerce_db:5435`), Redis (`IDistributedCache`)  
**Testing**: xUnit, FluentAssertions, Moq, EntityFrameworkCore.InMemory  
**Target Platform**: Docker Linux (Port `8003`), Local Dev (Port `5105`/`7035`)  
**Project Type**: RESTful Web API Microservice  
**Performance Goals**: < 50ms p95 response time for order and sub-order retrieval  
**Constraints**: Inward-Only, 0 compiler warnings under `Release`, 100% backward compatibility with default parameters  
**Scale/Scope**: ~3 file modifications (`OrderResponses.cs`, `OrderService.cs`, `appsettings.json`), 1 test suite addition  

---

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Requirement | Compliance Status | Notes |
| :--- | :--- | :--- | :--- |
| **I. Clean Architecture & Direct EF Core** | No Repository pattern; DTOs in Application; direct `ICommerceDbContext` | ✅ PASS | DTOs in `Commerce.Application/Services/Order/OrderResponses.cs`. Query mapping in `OrderService.cs`. |
| **II. Synchronous REST Orchestration** | No RabbitMQ, MassTransit, Saga, Outbox | ✅ PASS | Pure synchronous REST queries. No message broker involved. |
| **III. Immutable Infrastructure & Ports** | Container port 8003, DB 5435 | ✅ PASS | All ports unchanged. |
| **IV. Standardized System-Wide Errors** | 100% English sentence case, SCREAMING_SNAKE_CASE | ✅ PASS | All domain exceptions follow standard convention. |
| **V. Inward-Only Repository Boundary** | No external repository links | ✅ PASS | 100% self-contained inside `CommerceService`. |

**Gate Evaluation**: PASS (0 violations).

---

## Project Structure

### Documentation (this feature)

```text
specs/039-shipment-items-and-order-voucher-breakdown/
├── spec.md                  # Feature specification
├── plan.md                  # This implementation plan
├── research.md              # Phase 0 research & architectural decisions
├── data-model.md            # Phase 1 domain & DTO data models
├── quickstart.md            # Phase 1 validation scenarios
├── checklists/
│   └── requirements.md      # Spec quality checklist
└── contracts/
    ├── order-response.json             # Contract schema for OrderResponse
    └── sub-order-detail-response.json  # Contract schema for SubOrderDetailResponse
```

### Source Code Touches

```text
Commerce.Application/
└── Services/
    └── Order/
        ├── OrderResponses.cs    # Add default parameters: TotalItemsAmount, TotalShippingFeeAmount, TotalDiscountAmount to OrderResponse; SellerReceiveAmount, PlatformFeeAmount, PlatformFeePercent to SubOrderDetailResponse
        └── OrderService.cs      # Map financial sums in GetOrderDetailAsync; map seller payout in GetOrderDetailAsync & GetSubOrderDetailAsync; fallback platform fee hygiene

Commerce.Api/
└── appsettings.json         # Ensure "PlatformFee": { "DefaultPercent": 5.0 } is configured

tests/Commerce.UnitTests/
└── Application/
    └── OrderFinancialAggregationTests.cs # Automated tests for master order sums and sub-order seller payout transparency
```

---

## Implementation Steps & Blast Radius

### Step 1: Contract Updates (`OrderResponses.cs`)
1. In `OrderResponse`:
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
   ```
2. In `SubOrderDetailResponse`:
   ```csharp
   public sealed record SubOrderDetailResponse(
       Guid SubOrderId,
       string SubOrderNo,
       Guid OrderId,
       Guid BuyerId,
       Guid SellerId,
       string ShopName,
       string Status,
       string PaymentMethod,
       ShippingAddressSnapshot ShippingAddress,
       string ContactPhone,
       decimal ItemsAmount,
       decimal ProductDiscountAmount,
       decimal ShopDiscountAmount,
       decimal SystemDiscountAmount,
       decimal DiscountAmount,
       decimal ShippingFeeAmount,
       decimal TotalAmount,
       DateTimeOffset CreatedAt,
       List<SubOrderItemResponse> Items,
       string? CarrierCode = null,
       string? TrackingCode = null,
       bool ShipmentPendingCreation = false,
       string? LabelPrintUrl = null,
       DateTimeOffset? SellerAcceptedAt = null,
       DateTimeOffset? ShippedAt = null,
       DateTimeOffset? DeliveredAt = null,
       List<AppliedVoucherDetail>? AppliedVouchers = null,
       decimal SellerReceiveAmount = 0m,
       decimal PlatformFeeAmount = 0m,
       decimal? PlatformFeePercent = null);
   ```

### Step 2: Application Service Mapping (`OrderService.cs`)
1. In `GetOrderDetailAsync`:
   - Compute totals:
     ```csharp
     var totalItemsAmount = order.SubOrders.Sum(s => s.ItemsAmount);
     var totalShippingFeeAmount = order.SubOrders.Sum(s => s.ShippingFeeAmount);
     var totalDiscountAmount = order.SubOrders.Sum(s => s.ShopDiscountAmount + s.ProductDiscountAmount + s.SystemDiscountAmount);
     ```
   - When mapping `subOrderResponses`, pass:
     ```csharp
     so.SellerReceiveAmount,
     so.PlatformFeeAmount,
     so.PlatformFeePercent
     ```
   - Pass `totalItemsAmount`, `totalShippingFeeAmount`, `totalDiscountAmount` to `new OrderResponse(...)`.
2. In `GetSubOrderDetailAsync`:
   - Pass `so.SellerReceiveAmount`, `so.PlatformFeeAmount`, `so.PlatformFeePercent` to `new SubOrderDetailResponse(...)`.
3. In `GetActivePlatformMarkupPercentAsync`:
   - Update the final fallback from `0.0m` to `5.0m` (or read from `_configuration.GetValue<decimal>("PlatformFee:DefaultPercent", 5.0m)`).

### Step 3: Configuration Hygiene (`appsettings.json`)
- Add `"PlatformFee": { "DefaultPercent": 5.0 }` to root `appsettings.json`.

### Step 4: Unit Test Suite (`OrderFinancialAggregationTests.cs`)
- Add tests in `tests/Commerce.UnitTests/Application/OrderFinancialAggregationTests.cs`:
  - `GetOrderDetailAsync_ShouldAggregateMasterOrderTotals_Accurately`: Multiple sub-orders with vouchers verify `TotalItemsAmount`, `TotalShippingFeeAmount`, `TotalDiscountAmount`, and mathematical invariant `TotalAmount == TotalItemsAmount + TotalShippingFeeAmount - TotalDiscountAmount`.
  - `GetSubOrderDetailAsync_ShouldReturnSellerSettlementFields_Accurately`: Verify `SellerReceiveAmount`, `PlatformFeeAmount`, `PlatformFeePercent` matching entity values.
  - `GetOrderDetailAsync_WhenSubOrdersHaveNoDiscounts_ShouldReturnZeroTotalDiscount`: Zero discount edge case.

---

## Complexity Tracking

> No violations of Constitution principles. No complexity tracking needed.
