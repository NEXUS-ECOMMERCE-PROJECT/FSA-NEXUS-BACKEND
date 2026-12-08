namespace Commerce.Application.Interfaces;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public sealed record CatalogProductCheckResult(
    Guid SkuId,
    Guid ProductId,
    Guid SellerId,
    string ProductName,
    decimal UnitPrice,
    bool IsPurchasable,
    int StockQuantity = 100,
    string? ErrorReason = null,
    int WeightGrams = 0,
    string? SaleType = "Regular",
    int LengthCm = 0,
    int WidthCm = 0,
    int HeightCm = 0);

public sealed record CatalogVariantSwitchResult(
    bool IsValid,
    Guid ProductId,
    Guid SellerId,
    Guid NewSkuId,
    string NewSkuName,
    decimal NewUnitPrice,
    bool IsPurchasable,
    int WeightGrams = 200,
    int LengthCm = 0,
    int WidthCm = 0,
    int HeightCm = 0);

public sealed record CatalogProductSummaryResult(
    Guid ProductId,
    Guid SellerId,
    string Name,
    string SaleType,
    string Status,
    bool HasActiveVariant);

public sealed record CatalogPurchaseSyncRequest(
    Guid BuyerId,
    Guid OrderId,
    Guid ProductId,
    DateTimeOffset? CompletedAt = null);

public interface ICatalogClient
{
    Task<CatalogProductCheckResult?> GetSkuDetailsAsync(
        Guid skuId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, CatalogProductCheckResult>> GetSkuBatchDetailsAsync(
        IEnumerable<Guid> skuIds,
        CancellationToken cancellationToken = default);

    Task<CatalogProductSummaryResult?> GetProductDetailsAsync(
        Guid productId,
        CancellationToken cancellationToken = default);

    Task<CatalogVariantSwitchResult> ValidateVariantSwitchAsync(
        Guid currentSkuId,
        Guid newSkuId,
        CancellationToken cancellationToken = default);

    Task<bool> SyncPurchaseRecordAsync(
        CatalogPurchaseSyncRequest request,
        CancellationToken cancellationToken = default);

    Task<int> SyncPurchasesBatchAsync(
        Guid buyerId,
        Guid orderId,
        IEnumerable<Guid> productIds,
        DateTimeOffset? completedAt = null,
        CancellationToken cancellationToken = default);

    Task<bool> MarkVariantsOrderedAsync(
        IEnumerable<Guid> variantIds,
        CancellationToken cancellationToken = default);
}
