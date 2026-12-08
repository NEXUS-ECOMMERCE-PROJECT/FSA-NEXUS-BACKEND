using System;
using User.Domain.Base;
using User.Domain.Enums;

namespace User.Domain.Entities;

public class SellerProfile : BaseEntity<Guid>
{
    public required Guid UserId { get; set; }
    public required string ShopName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? BusinessEmail { get; set; }
    public string? IdCardFrontUrl { get; set; }
    public string? IdCardBackUrl { get; set; }
    public string? BusinessLicenseUrl { get; set; }
    public required string PickupAddress { get; set; }
    public required int ProvinceId { get; set; }
    public required int DistrictId { get; set; }
    public required string WardCode { get; set; }
    public required string Hotline { get; set; }
    public required SellerProfileStatus Status { get; set; } = SellerProfileStatus.Pending;
    public string? RejectionReason { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }

    /// <summary>
    /// False when the warehouse could not be created in Fulfillment while the seller was approved. The seller is still approved, but cannot ship
    /// until the warehouse exists; the retry worker and the admin retry action set it back to true.
    /// </summary>
    public bool WarehouseReady { get; set; } = true;

    public string? ShowcaseConfigJson { get; set; }
    public DateTimeOffset? ShowcaseUpdatedAt { get; set; }

    // Navigation
    public User? User { get; set; }
    public User? ReviewedByUser { get; set; }

    public void Suspend(string reason, Guid? adminId = null)
    {
        Status = SellerProfileStatus.Suspended;
        RejectionReason = reason;
        ReviewedBy = adminId;
        ReviewedAt = DateTimeOffset.UtcNow;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Reactivate()
    {
        Status = SellerProfileStatus.Approved;
        UpdatedAt = DateTimeOffset.UtcNow;
    }
}
