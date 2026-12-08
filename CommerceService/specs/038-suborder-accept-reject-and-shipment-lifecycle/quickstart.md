# Quickstart & Verification Guide: SubOrder Accept/Reject API

**Feature**: `038-suborder-accept-reject-and-shipment-lifecycle`  
**Date**: 2026-11-27  

---

## 1. Prerequisites

- .NET 8.0 SDK installed (`dotnet --version` >= 8.0.0).
- PostgreSQL running locally on port `5435` (or mock database for unit tests).
- Valid JWT token with role `seller` or `admin`.

---

## 2. Automated Test Verification

Run the full CommerceService test suite under Release configuration:

```powershell
dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release
```

Expected output:
- **100% Tests Passed**.
- **0 Failures, 0 Errors**.

Run targeted tests for SubOrder lifecycle:

```powershell
dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release --filter "FullyQualifiedName~OrderLifecycleTests"
```

---

## 3. Manual / Integration Verification Scenarios

### Scenario 1: Seller Accepts SubOrder Successfully (HTTP 200 OK)

1. **Invoke Endpoint:**
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/accept" \
     -H "Authorization: Bearer <SELLER_JWT>" \
     -H "Content-Type: application/json" \
     -d '{"pickShiftId": 2, "note": "Order packed and ready for GHN"}'
   ```

2. **Expected Response (HTTP 200 OK):**
   ```json
   {
     "subOrderId": "{subOrderId}",
     "subOrderNo": "SUB-20261127-...",
     "status": "Confirmed",
     "carrierCode": "GHN",
     "trackingCode": "GHN...",
     "labelPrintUrl": "https://...",
     "shipmentPendingCreation": false,
     "acceptedAt": "2026-11-27T..."
   }
   ```

3. **Verify Database:**
   - `sub_orders.status` is updated to `Confirmed` (`1`).
   - `sub_orders.seller_accepted_at` is populated.
   - `order_status_histories` contains an entry with `from_status = Paid`, `to_status = Confirmed`, `actor_role = Seller`.

---

### Scenario 2: Seller Accepts SubOrder When GHN Carrier Is Transiently Unavailable

1. **Simulate GHN Failure**: FulfillmentService returns HTTP 503 or timeout.
2. **Invoke Endpoint:**
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/accept" \
     -H "Authorization: Bearer <SELLER_JWT>" \
     -H "Content-Type: application/json" \
     -d '{"pickShiftId": 1}'
   ```
3. **Expected Response (HTTP 200 OK):**
   - `status`: `"Confirmed"`
   - `shipmentPendingCreation`: `true`
   - `trackingCode`: `null`
4. **Subsequent Action**: Seller or system can call `POST /api/v1/sub-orders/{subOrderId}/shipments/retry` once GHN is recovered.

---

### Scenario 3: Unauthorized Access Rejected (HTTP 403 Forbidden)

1. User A (not the seller of the sub-order) calls accept on User B's sub-order:
   ```bash
   curl -X POST "http://localhost:8003/api/v1/sub-orders/{subOrderId}/accept" \
     -H "Authorization: Bearer <WRONG_USER_JWT>"
   ```
2. **Expected Response (HTTP 403 Forbidden):**
   ```json
   {
     "status": 403,
     "errorCode": "FORBIDDEN",
     "detail": "You do not have permission to manage this sub-order."
   }
   ```
