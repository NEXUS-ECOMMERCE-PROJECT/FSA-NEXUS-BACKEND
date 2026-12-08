# Research & Technical Decisions: SubOrder Accept/Reject API & Shipment Lifecycle

**Feature**: `038-suborder-accept-reject-and-shipment-lifecycle`  
**Date**: 2026-11-27  
**Status**: Completed  

---

## 1. Technical Decisions & Rationale

### Decision 1: Exposing Canonical Direct Routes for SubOrder Acceptance and Rejection

- **Decision**: Introduce `[HttpPost("/api/v1/sub-orders/{subOrderId:guid}/accept")]` and `[HttpPost("/api/v1/sub-orders/{subOrderId:guid}/reject")]` in `OrdersController.cs` alongside the existing `/api/v1/orders/{orderId}/...` routes.
- **Rationale**:
  - The seller portal navigates to `/seller/orders/{subOrderId}`, treating the `SubOrder` as the primary operational aggregate.
  - Forcing the client to find and provide the parent Master `orderId` introduces cognitive overhead and caused the critical demo bug where passing `subOrderId` in place of `orderId` resulted in 404/not found errors.
  - Conforms to RESTful resource hierarchy: `SubOrder` has its own identity and endpoints (`GET /api/v1/sub-orders/{id}`, `POST /api/v1/sub-orders/{id}/cancel`, `POST /api/v1/sub-orders/{id}/shipments/retry`).
- **Alternatives Considered**:
  - *Option A: Force Frontend to retrieve Master `orderId` first*: Rejected because it requires FE to make an extra API call or extract nested IDs, adding latency and error probability.
  - *Option B: Replace old route entirely*: Rejected because it would break existing integration tests and external consumers relying on `POST /api/v1/orders/{orderId}/accept`.

---

### Decision 2: Query Resolution Strategy in Service Layer

- **Decision**: Update `OrderService.SellerAcceptSubOrderAsync` and `SellerRejectSubOrderAsync` (or provide dedicated direct overloads) to locate the sub-order by:
  ```csharp
  var so = await _dbContext.SubOrders
      .Include(s => s.Items)
      .Include(s => s.Order)
      .FirstOrDefaultAsync(s => s.Id == effectiveSubOrderId, ct)
      ?? throw new EntityNotFoundException("SUB_ORDER_NOT_FOUND", "SubOrder", effectiveSubOrderId);
  ```
  Where `effectiveSubOrderId` resolves to `subOrderId` from route, falling back to `request.SubOrderId`.
- **Rationale**:
  - Eliminates the brittle `s.Id == request.SubOrderId && s.OrderId == orderId` check when `orderId` is either omitted or passed as `subOrderId`.
  - Security check `so.SellerId != sellerId` continues to strictly enforce buyer/seller authorization via `HttpContext.GetUserId()`.
- **Alternatives Considered**:
  - *Strict composite key check*: Rejected because Master `orderId` is not required to identify a `SubOrder` uniquely (its primary key `Id` is already a globally unique UUID).

---

### Decision 3: Carrier Shipment Trigger & Transient Failure Resilience

- **Decision**: When the seller accepts a sub-order, CommerceService synchronously invokes `_fulfillmentClient.CreateShipmentAsync(shipmentRequest, ct)`.
  - **Success case**: Persist `TrackingCode`, `CarrierCode` ("GHN"), `LabelPrintUrl`, set `ShipmentPendingCreation = false`.
  - **Transient failure case (Timeout / 503 from Fulfillment or GHN API)**:
    Log warning, retain `so.Status = SubOrderStatus.Confirmed`, set `so.ShipmentPendingCreation = true`.
    The seller's order is still confirmed, preventing an aborted checkout flow. The seller or automated background worker can subsequently invoke `POST /api/v1/sub-orders/{subOrderId}/shipments/retry`.
- **Rationale**:
  - Follows e-commerce industry best practices (Shopee, TikTok Shop): third-party carrier network glitches during peak hours should not cancel or reject the seller's confirmation.
  - Leverages the existing `RetryCreateShipmentAsync` logic already present in `OrderService.cs`.
- **Alternatives Considered**:
  - *Fail-Closed Rollback on carrier error*: Rejected because rejecting the seller's confirmation just because GHN's webhook/API is momentarily slow degrades seller experience.
  - *Async Message Queue (RabbitMQ/MassTransit)*: Strictly forbidden by CommerceService Constitution (repealed in v1.4.0).

---

### Decision 4: Response Payload Design

- **Decision**: Return a pure DTO `SellerAcceptSubOrderResponse`:
  ```csharp
  public sealed record SellerAcceptSubOrderResponse(
      Guid SubOrderId,
      string SubOrderNo,
      string Status,
      string? CarrierCode,
      string? TrackingCode,
      string? LabelPrintUrl,
      bool ShipmentPendingCreation,
      DateTimeOffset AcceptedAt
  );
  ```
- **Rationale**:
  - Provides the frontend with immediate confirmation details and shipping credentials in a single round-trip.
  - If `shipmentPendingCreation == true`, the frontend knows immediately to display the "Retry Shipment Creation" action button.
- **Alternatives Considered**:
  - *Returning anonymous object `new { subOrderId, status = "Confirmed" }`*: Rejected because it hides carrier tracking information and violates the typed contract standard.

---

## 2. Risk & Impact Analysis

| Risk | Level | Mitigation |
| :--- | :---: | :--- |
| Concurrency: Seller double-clicks "Accept" | Low | Database row versioning (`RowVersion`) and check `Status != SubOrderStatus.Paid && !(PaymentMethod == Cod && Status == PendingPayment)` throws `INVALID_STATUS` on the second call. |
| Authorization: Malicious user calls accept on another shop's order | Low | Explicit check `if (so.SellerId != sellerId) throw new CommerceDomainException("FORBIDDEN", ...)` guarantees cross-tenant isolation. |
| Regression on existing callers | Zero | Existing route `POST /api/v1/orders/{orderId}/accept` remains intact and fully functional. |
