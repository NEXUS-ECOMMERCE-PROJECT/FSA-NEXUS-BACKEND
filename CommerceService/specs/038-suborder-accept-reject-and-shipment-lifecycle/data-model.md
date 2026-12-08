# Data Model & State Machine: SubOrder Accept/Reject & Shipment Lifecycle

**Feature**: `038-suborder-accept-reject-and-shipment-lifecycle`  
**Date**: 2026-11-27  
**Status**: Completed  

---

## 1. Domain Entities & Invariants

### 1.1. `SubOrder` Entity (`Commerce.Domain/Entities/SubOrder.cs`)

The `SubOrder` entity represents an individual seller's fulfillment obligation within a checkout group.

| Property | Type | Nullable | Description |
| :--- | :--- | :---: | :--- |
| `Id` | `Guid` | No | Primary key (UUID). |
| `SubOrderNo` | `string` | No | Human-readable identifier (e.g. `SUB-20261127-80E738`). |
| `OrderId` | `Guid` | No | Parent Master Order reference. |
| `BuyerId` | `Guid` | No | Buyer user identity. |
| `SellerId` | `Guid` | No | Shop/seller user identity. |
| `Status` | `SubOrderStatus` | No | Current lifecycle state enum. |
| `PaymentMethod` | `PaymentMethod` | No | `Wallet` (0) or `Cod` (2). |
| `SellerAcceptedAt` | `DateTimeOffset?` | Yes | Timestamp when shop confirmed the order. Set upon acceptance. |
| `CarrierCode` | `string?` | Yes | Carrier code (e.g., `"GHN"`). |
| `TrackingCode` | `string?` | Yes | Real tracking code issued by carrier. |
| `LabelPrintUrl` | `string?` | Yes | Direct URL to carrier's shipping label. |
| `ShipmentPendingCreation` | `bool` | No | Flag set to `true` if carrier creation failed transiently and requires retry. |
| `RowVersion` | `long` | No | Optimistic concurrency token. |

---

## 2. State Machine Transitions

```mermaid
stateDiagram-v2
    [*] --> PendingPayment: Order created
    PendingPayment --> Paid: Wallet payment success
    
    Paid --> Confirmed: POST /api/v1/sub-orders/{subOrderId}/accept\n(Seller confirms order, triggers GHN shipment)
    PendingPayment --> Confirmed: POST /api/v1/sub-orders/{subOrderId}/accept\n(For COD orders only)
    
    Paid --> Cancelled: POST /api/v1/sub-orders/{subOrderId}/reject\n(Seller rejects out-of-stock order, refund triggered)
    PendingPayment --> Cancelled: POST /api/v1/sub-orders/{subOrderId}/reject\n(Seller rejects COD order)
    
    Confirmed --> Preparing: Carrier webhook (ReadyToPick)
    Confirmed --> Cancelled: Dispute / Admin cancellation
```

### Transition Validation Rules

1. **Acceptance Rule (`SellerAcceptSubOrder`)**:
   - Condition: `so.Status == SubOrderStatus.Paid || (so.PaymentMethod == PaymentMethod.Cod && so.Status == SubOrderStatus.PendingPayment)`
   - Violation Error: HTTP 400 Bad Request, Code: `INVALID_STATUS`, Message: `"Sub-order cannot be accepted in its current status."`
   - Actor: Seller owning the shop (`so.SellerId == sellerId`).
   - Side Effects:
     - `so.Status = SubOrderStatus.Confirmed`
     - `so.SellerAcceptedAt = DateTimeOffset.UtcNow`
     - `so.UpdatedAt = DateTimeOffset.UtcNow`
     - Inserts record into `OrderStatusHistories` (`FromStatus: Paid/PendingPayment`, `ToStatus: Confirmed`, `ActorRole: Seller`).

2. **Rejection Rule (`SellerRejectSubOrder`)**:
   - Condition: `so.Status == SubOrderStatus.Paid || so.Status == SubOrderStatus.PendingPayment || so.Status == SubOrderStatus.Confirmed`
   - Violation Error: HTTP 400 Bad Request, Code: `INVALID_STATUS`, Message: `"Sub-order cannot be rejected in its current status."`
   - Side Effects:
     - `so.Status = SubOrderStatus.Cancelled`
     - `so.CancelledAt = DateTimeOffset.UtcNow`
     - Records cancellation entry in `OrderCancellations`.
     - Releases inventory reservations via `_fulfillmentClient.ReleaseStockAsync`.
     - If paid via Wallet (`so.PaymentMethod == PaymentMethod.Wallet && wasPaid`), creates `OrderRefund` and initiates wallet refund.

---

## 3. Audit Log Model (`OrderStatusHistory`)

Every status change triggered by seller accept or reject MUST append an immutable audit log entry:

```csharp
new OrderStatusHistory
{
    Id = Guid.NewGuid(),
    SubOrderId = so.Id,
    FromStatus = previousStatus,
    ToStatus = SubOrderStatus.Confirmed, // or SubOrderStatus.Cancelled
    ActorRole = OrderActorRole.Seller,
    Reason = !string.IsNullOrWhiteSpace(request.Note) ? request.Note : "Seller accepted sub-order for fulfillment.",
    CreatedAt = DateTimeOffset.UtcNow
}
```
