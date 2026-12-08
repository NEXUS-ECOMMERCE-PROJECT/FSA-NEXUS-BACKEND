namespace Fulfillment.Domain.Entities;

using System;
using System.Collections.Generic;
using Fulfillment.Domain.Base;
using Fulfillment.Domain.Exceptions;

public class InventoryItem : BaseEntity<Guid>
{
    public required Guid SkuId { get; set; }
    public required Guid WarehouseId { get; set; }
    public int TotalQuantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int? AvailableQuantity { get; set; }
    public int SoldQuantity { get; set; } = 0;
    public int MinStockThreshold { get; set; } = 10;
    public bool IsLowStockAlertEnabled { get; set; } = true;
    public DateTimeOffset LastMovementAt { get; set; } = DateTimeOffset.UtcNow;

    public bool IsLowStock => IsLowStockAlertEnabled && (AvailableQuantity ?? TotalQuantity) <= MinStockThreshold;

    // Navigation
    public Warehouse? Warehouse { get; set; }
    public ICollection<InventoryReservationItem> ReservationItems { get; set; } = new List<InventoryReservationItem>();
    public ICollection<InventoryLedger> Ledgers { get; set; } = new List<InventoryLedger>();

    public static InventoryItem Create(Guid skuId, Guid warehouseId, int initialQuantity)
    {
        return new InventoryItem
        {
            SkuId = skuId,
            WarehouseId = warehouseId,
            TotalQuantity = initialQuantity,
            ReservedQuantity = 0,
            AvailableQuantity = initialQuantity,
            SoldQuantity = 0,
            MinStockThreshold = 10,
            IsLowStockAlertEnabled = true,
            LastMovementAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    public void Adjust(int deltaQuantity)
    {
        int newTotal = TotalQuantity + deltaQuantity;

        if (newTotal < 0)
        {
            throw new BusinessRuleValidationException("Total quantity cannot be negative.");
        }

        TotalQuantity = newTotal;
        AvailableQuantity = TotalQuantity;
        LastMovementAt = DateTimeOffset.UtcNow;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Hold(int quantity)
    {
        if (quantity <= 0)
        {
            throw new BusinessRuleValidationException("Quantity to hold must be greater than zero.");
        }

        var available = AvailableQuantity ?? TotalQuantity;
        if (available < quantity)
        {
            throw new InsufficientInventoryException(SkuId, quantity, available);
        }

        TotalQuantity -= quantity;
        ReservedQuantity += quantity;
        AvailableQuantity = TotalQuantity;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void CommitHold(int quantity)
    {
        if (quantity <= 0)
        {
            throw new BusinessRuleValidationException("Quantity to commit must be greater than zero.");
        }

        if (ReservedQuantity < quantity)
        {
            throw new BusinessRuleValidationException("Reserved quantity is insufficient to commit.");
        }

        // TotalQuantity was already reduced when the hold was placed; committing converts the hold into sold movement.
        ReservedQuantity -= quantity;
        AvailableQuantity = TotalQuantity;
        SoldQuantity += quantity;
        LastMovementAt = DateTimeOffset.UtcNow;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void ReleaseHold(int quantity)
    {
        if (quantity <= 0)
        {
            throw new BusinessRuleValidationException("Quantity to release must be greater than zero.");
        }

        if (ReservedQuantity < quantity)
        {
            throw new BusinessRuleValidationException("Reserved quantity is insufficient to release.");
        }

        ReservedQuantity -= quantity;
        TotalQuantity += quantity;
        AvailableQuantity = TotalQuantity;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void RestoreCommitted(int quantity)
    {
        if (quantity <= 0)
        {
            throw new BusinessRuleValidationException("Quantity to restore must be greater than zero.");
        }

        TotalQuantity += quantity;
        AvailableQuantity = TotalQuantity;
        SoldQuantity = Math.Max(0, SoldQuantity - quantity);
        LastMovementAt = DateTimeOffset.UtcNow;
        UpdatedAt = DateTimeOffset.UtcNow;
    }
}
