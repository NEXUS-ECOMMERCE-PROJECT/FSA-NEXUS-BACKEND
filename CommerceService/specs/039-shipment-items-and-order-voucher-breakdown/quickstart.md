# Quickstart & Verification Guide: Order Financial Breakdown & Seller Settlement Transparency

**Feature**: `039-shipment-items-and-order-voucher-breakdown`  
**Target Service**: `CommerceService` (Port `8003`, Database `commerce_db:5435`)  
**Date**: 2026-11-29  

---

## 1. Prerequisites & Environment Setup

- **.NET SDK**: .NET 8.0 installed (`dotnet --version` >= 8.0.x).
- **Workspace**: Root directory of `CommerceService` (`Commerce.sln`).
- **Configuration Check**: `appsettings.json` contains `"PlatformFee": { "DefaultPercent": 5.0 }`.

---

## 2. Compilation Check

```powershell
dotnet build Commerce.sln -c Release
```
- **Expected Outcome**: `Build succeeded. 0 Warning(s), 0 Error(s)`.

---

## 3. Automated Unit Testing

Run targeted tests to verify mathematical invariants, master order totals, and seller settlement transparency:

```powershell
# Run the complete test suite
dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release

# Run targeted financial & order lifecycle tests
dotnet test tests/Commerce.UnitTests/Commerce.UnitTests.csproj -c Release --filter "FullyQualifiedName~OrderFinancial"
```

- **Expected Outcome**: All tests pass (>= 723 passing tests, 0 failed).

---

## 4. End-to-End API Verification Scenarios

### Scenario 1: Buyer Views Master Order Financial Breakdown
- **Request**:
  ```http
  GET /api/v1/orders/11112222-3333-4444-5555-666677778888
  Authorization: Bearer <buyer-token>
  ```
- **Validation Points**:
  - Response status: `200 OK`.
  - Properties present: `totalItemsAmount`, `totalShippingFeeAmount`, `totalDiscountAmount`, `totalAmount`.
  - Invariant check:
    $$\text{totalAmount} == \text{totalItemsAmount} + \text{totalShippingFeeAmount} - \text{totalDiscountAmount}$$
  - `appliedVouchers`: Array of applied vouchers with code and discount amounts.
  - See [order-response.json](contracts/order-response.json).

---

### Scenario 2: Seller Views SubOrder Settlement Breakdown
- **Request**:
  ```http
  GET /api/v1/sub-orders/80e7381a-7c95-4243-ad13-9afd950115b9
  Authorization: Bearer <seller-token>
  ```
- **Validation Points**:
  - Response status: `200 OK`.
  - Properties present: `sellerReceiveAmount`, `platformFeeAmount`, `platformFeePercent`.
  - Calculation check:
    - $\text{NetSeller} = \text{itemsAmount} - \text{shopDiscountAmount} = 600,000$
    - $\text{platformFeeAmount} = \text{round}(600,000 \times 5\%) = 30,000$
    - $\text{sellerReceiveAmount} = 600,000 - 30,000 = 570,000$
    - $\text{totalAmount (buyer paid)} = 600,000 - 50,000 \text{ (platform voucher)} + 32,000 = 582,000$
  - The seller payout ($570,000$) is unaffected by the platform voucher subsidy ($50,000$).
  - See [sub-order-detail-response.json](contracts/sub-order-detail-response.json).

---

### Scenario 3: Backward Compatibility for Legacy Callers
- **Request**:
  Existing test suites creating `OrderResponse` or calling `GetOrderDetailAsync` without explicit new fields compile without errors.
- **Validation Points**:
  - Default values (`0m` and `null`) prevent `CS7036` missing argument errors.
