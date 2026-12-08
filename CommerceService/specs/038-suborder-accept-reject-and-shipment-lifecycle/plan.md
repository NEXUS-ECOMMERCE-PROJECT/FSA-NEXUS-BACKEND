# Implementation Plan: SubOrder Direct Accept/Reject API & Shipment Lifecycle Hardening

**Branch**: `038-suborder-accept-reject-and-shipment-lifecycle` | **Date**: 2026-11-27 | **Spec**: [spec.md](file:///d:/CommerceService/specs/038-suborder-accept-reject-and-shipment-lifecycle/spec.md)

**Input**: Feature specification from `specs/038-suborder-accept-reject-and-shipment-lifecycle/spec.md`

## Summary

This plan resolves the critical P0 defect identified during the 27/11/2026 demo where seller order acceptance failed to persist to the database ("Accept order chưa hoạt động – chưa có lưu trong db").
The implementation introduces:
1. **Direct SubOrder REST Routes**: Expose canonical routes `POST /api/v1/sub-orders/{subOrderId}/accept` and `POST /api/v1/sub-orders/{subOrderId}/reject` on `OrdersController.cs`, enabling the Seller Portal to manage sub-orders natively without Master `orderId` knowledge.
2. **Resilient Service Resolution**: Update `OrderService.SellerAcceptSubOrderAsync` and `SellerRejectSubOrderAsync` to locate sub-orders directly by `SubOrderId` and enforce `SellerId` ownership without failing if `OrderId` is omitted or matched against `SubOrderId`.
3. **Carrier Shipment Reliability**: Trigger GHN carrier shipment creation upon acceptance with optional `pickShiftId`. On transient GHN/Fulfillment timeout, transition sub-order to `Confirmed` and flag `ShipmentPendingCreation = true` for idempotent retry.
4. **Backward Compatibility**: Preserve existing `POST /api/v1/orders/{orderId}/accept` and `.../reject` endpoints with zero breaking changes for existing callers.

## Technical Context

**Language/Version**: C# 12 / .NET 8.0 (`net8.0`)  
**Primary Dependencies**: ASP.NET Core 8, EF Core 8 (`Npgsql.EntityFrameworkCore.PostgreSQL`), FluentValidation, Polly, Moq, FluentAssertions, xUnit  
**Storage**: PostgreSQL 16 (port `5435`, database `commerce_db`)  
**Testing**: xUnit (`tests/Commerce.UnitTests/Commerce.UnitTests.csproj`)  
**Target Platform**: Linux Docker Container (port `8003`) & Local Development (ports `5105`/`7035`)  
**Project Type**: ASP.NET Core Web API / Clean Architecture Microservice  
**Performance Goals**: < 100ms p95 response time for seller accept/reject; 0 compiler warnings on Release build  
**Constraints**: Inward-Only repository boundary, fail-closed external calls, no Repository pattern, no Message Brokers / Saga  
**Scale/Scope**: 4 source files touched (`OrdersController.cs`, `OrderService.cs`, `IOrderService.cs`, `OrderResponses.cs`), 1 unit test suite updated (`OrderLifecycleTests.cs`), 0 breaking changes  

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Compliance Status | Analysis & Verification |
| :--- | :---: | :--- |
| **I. Clean Architecture & Direct EF Core** | ✅ PASS | Direct access to `ICommerceDbContext.SubOrders` and `OrderStatusHistories`. No Repository or UnitOfWork pattern. |
| **II. Synchronous Typed REST & Fail-Closed** | ✅ PASS | Inter-service calls continue through `IFulfillmentClient.CreateShipmentAsync`. No Saga, Outbox, or Message Broker used. |
| **III. Immutable Infrastructure & REST Standards** | ✅ PASS | Container port `8003` and PostgreSQL `5435` remain unchanged. Adopts canonical plural route `/api/v1/sub-orders/{subOrderId}/accept`. |
| **IV. Standardized System-Wide Error Protocol** | ✅ PASS | 100% English sentence-case messages with SCREAMING_SNAKE_CASE codes (`SUB_ORDER_NOT_FOUND`, `INVALID_STATUS`, `FORBIDDEN`). |
| **V. Inward-Only Boundaries** | ✅ PASS | All code, DTOs, and documentation changes are 100% self-contained within `CommerceService`. |

*Gate Evaluation: PASSED. Zero constitution violations.*

## Project Structure

### Documentation (this feature)

```text
specs/038-suborder-accept-reject-and-shipment-lifecycle/
├── spec.md              # Feature specification
├── plan.md              # This implementation plan
├── research.md          # Phase 0 output: Technical decisions, rationale & alternatives
├── data-model.md        # Phase 1 output: Entity schema, state transitions & invariants
├── quickstart.md        # Phase 1 output: Runnable verification scenarios
└── contracts/
    └── sub-orders-accept-reject-api.yaml # OpenAPI 3.0 specification
```

### Source Code (repository root)

```text
Commerce.sln
├── Commerce.Domain/
│   └── Entities/
│       └── SubOrder.cs                 # Domain entity: Status, TrackingCode, ShipmentPendingCreation
├── Commerce.Application/
│   ├── Services/Order/
│   │   ├── IOrderService.cs            # Added direct accept/reject interface methods
│   │   ├── OrderRequests.cs           # Optional SubOrderId in body for direct route
│   │   ├── OrderResponses.cs          # Added SellerAcceptSubOrderResponse pure DTO
│   │   └── OrderService.cs             # Implemented direct resolution & shipment persistence
├── Commerce.Api/
│   └── Controllers/Public/
│       └── OrdersController.cs         # Added [HttpPost("/api/v1/sub-orders/{subOrderId:guid}/accept")]
│                                       # and [HttpPost("/api/v1/sub-orders/{subOrderId:guid}/reject")]
└── tests/
    └── Commerce.UnitTests/
        └── Application/
            └── OrderLifecycleTests.cs  # Unit tests covering direct accept, reject, and retry
```

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
| :---: | :---: | :---: |
| *None* | *N/A* | *N/A* |
