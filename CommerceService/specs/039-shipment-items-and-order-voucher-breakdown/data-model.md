# Phase 1 Data Model: Order Financial Breakdown & Seller Settlement Transparency

**Feature**: `039-shipment-items-and-order-voucher-breakdown`  
**Date**: 2026-11-29  
**Status**: Ready  

---

## 1. Domain Entities & Database Persistence (Zero Migration Needed)

Tất cả các thực thể nghiệp vụ dưới đây đã tồn tại sẵn trong tầng `Commerce.Domain` và bảng cơ sở dữ liệu `commerce_db:5435`:

```mermaid
erDiagram
    Order ||--|{ SubOrder : contains
    SubOrder ||--|{ SubOrderItem : has
    SubOrder ||--o{ DiscountCodeUsage : applies

    Order {
        Guid Id PK
        string OrderNo
        Guid BuyerId
        OrderStatus Status
        decimal TotalAmount
        DateTimeOffset PaymentDeadlineAt
        DateTimeOffset CreatedAt
    }

    SubOrder {
        Guid Id PK
        Guid OrderId FK
        Guid SellerId
        Guid BuyerId
        SubOrderStatus Status
        decimal ItemsAmount
        decimal ProductDiscountAmount
        decimal ShopDiscountAmount
        decimal SystemDiscountAmount
        decimal ShippingFeeAmount
        decimal TotalAmount
        decimal SellerReceiveAmount
        decimal PlatformFeeAmount
        decimal PlatformFeePercent
        DateTimeOffset CreatedAt
    }

    SubOrderItem {
        Guid Id PK
        Guid SubOrderId FK
        Guid ProductId
        Guid SkuId
        string ProductNameSnapshot
        int Quantity
        decimal UnitPrice
        decimal LineTotal
    }

    DiscountCodeUsage {
        Guid Id PK
        Guid OrderId FK
        Guid SubOrderId FK
        Guid DiscountCodeId FK
        decimal DiscountAmount
    }
```

---

## 2. Updated Application DTOs (`Commerce.Application/Services/Order/OrderResponses.cs`)

### 2.1. `OrderResponse` (Updated with Master Financial Breakdown)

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

#### Thuộc Tính & Quy Tắc Tính Toán:
| Thuộc tính | Kiểu dữ liệu | Nguồn dữ liệu & Công thức | Ý nghĩa nghiệp vụ |
| :--- | :--- | :--- | :--- |
| `TotalItemsAmount` | `decimal` | `order.SubOrders.Sum(s => s.ItemsAmount)` | Tổng giá trị danh mục hàng hóa trước khi giảm giá của toàn bộ các shop |
| `TotalShippingFeeAmount` | `decimal` | `order.SubOrders.Sum(s => s.ShippingFeeAmount)` | Tổng cước vận chuyển giao vận GHN qua tất cả các shop |
| `TotalDiscountAmount` | `decimal` | `order.SubOrders.Sum(s => s.ShopDiscountAmount + s.ProductDiscountAmount + s.SystemDiscountAmount)` | Tổng số tiền giảm giá từ toàn bộ các mã voucher (Shop, Sản phẩm, Sàn Nexus) |
| `TotalAmount` | `decimal` | `order.TotalAmount` | Số tiền thực tế người mua phải trả cho đơn hàng tổng |
| `AppliedVouchers` | `List<AppliedVoucherDetail>?` | Tách từ `DiscountCodeUsages` nhóm theo mã voucher | Danh sách chi tiết các voucher đã áp dụng cho đơn |
| `SubOrders` | `List<SubOrderDetailResponse>` | Danh sách các đơn hàng con theo shop | Chi tiết các đơn theo từng người bán |

---

### 2.2. `SubOrderDetailResponse` (Updated with Seller Settlement Fields)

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

#### Thuộc Tính & Quy Tắc Tính Toán:
| Thuộc tính | Kiểu dữ liệu | Nguồn dữ liệu từ `SubOrder` | Ý nghĩa nghiệp vụ |
| :--- | :--- | :--- | :--- |
| `ItemsAmount` | `decimal` | `so.ItemsAmount` | Tổng tiền hàng của riêng shop này |
| `ShopDiscountAmount` | `decimal` | `so.ShopDiscountAmount` | Số tiền giảm giá do Shop tự tài trợ |
| `SystemDiscountAmount` | `decimal` | `so.SystemDiscountAmount` | Số tiền giảm giá do Sàn Nexus tài trợ (không trừ vào tiền shop) |
| `DiscountAmount` | `decimal` | `so.DiscountAmount` | Tổng tiền giảm trừ áp dụng cho người mua trên shop này |
| `ShippingFeeAmount` | `decimal` | `so.ShippingFeeAmount` | Phí vận chuyển giao hàng GHN của kiện hàng shop này |
| `TotalAmount` | `decimal` | `so.TotalAmount` | Tổng tiền người mua trả cho đơn con này |
| `SellerReceiveAmount` | `decimal` | `so.SellerReceiveAmount` | Số tiền thực nhận mà Shop sẽ được cộng vào ví sau khi trừ phí sàn |
| `PlatformFeeAmount` | `decimal` | `so.PlatformFeeAmount` | Số tiền phí hoa hồng nền tảng Nexus trích thu từ shop |
| `PlatformFeePercent` | `decimal?` | `so.PlatformFeePercent` | Tỷ lệ phần trăm hoa hồng sàn đã chốt tại thời điểm đặt hàng (ví dụ 5.0) |

---

## 3. Mathematical Invariants & Accounting Rules

### 3.1. Master Order Accounting Invariant
$$\text{TotalAmount} = \text{TotalItemsAmount} + \text{TotalShippingFeeAmount} - \text{TotalDiscountAmount}$$

### 3.2. SubOrder Payout Formula (Shopee / TikTok Shop Standard)
$$\text{NetSeller} = \max(0, \text{ItemsAmount} - \text{ProductDiscountAmount} - \text{ShopDiscountAmount})$$
$$\text{PlatformFeeAmount} = \text{round}\left(\text{NetSeller} \times \frac{\text{PlatformFeePercent}}{100}\right)$$
$$\text{SellerReceiveAmount} = \max(0, \text{NetSeller} - \text{PlatformFeeAmount})$$
$$\text{TotalAmount (Khách trả)} = \max(0, \text{NetSeller} - \text{SystemDiscountAmount}) + \text{ShippingFeeAmount}$$

### 3.3. Reconciliation Check
$$\text{TotalAmount} = \text{SellerReceiveAmount} + (\text{PlatformFeeAmount} - \text{SystemDiscountAmount}) + \text{ShippingFeeAmount}$$
*Lưu ý: Khoản voucher sàn $\text{SystemDiscountAmount}$ do Nexus bù lỗ / chi trả từ quỹ marketing, không làm giảm $\text{SellerReceiveAmount}$ của người bán.*
