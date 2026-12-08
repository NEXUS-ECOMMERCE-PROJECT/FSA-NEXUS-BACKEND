namespace User.Application.Services.Seller;

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

public sealed record SellerOwnProfileResponseDto(
    [property: JsonPropertyName("sellerId")] string SellerId,
    [property: JsonPropertyName("shopId")] string ShopId,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("shopName")] string ShopName,
    [property: JsonPropertyName("avatarUrl")] string? AvatarUrl,
    [property: JsonPropertyName("businessEmail")] string? BusinessEmail,
    [property: JsonPropertyName("hotline")] string Hotline,
    [property: JsonPropertyName("pickupAddress")] string PickupAddress,
    [property: JsonPropertyName("provinceId")] int ProvinceId,
    [property: JsonPropertyName("districtId")] int DistrictId,
    [property: JsonPropertyName("wardCode")] string WardCode,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("ratingAvg")] double RatingAvg,
    [property: JsonPropertyName("reputationScore")] int ReputationScore,
    [property: JsonPropertyName("trustLevel")] string? TrustLevel,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset? UpdatedAt,
    [property: JsonPropertyName("sellerReputationScore")] int SellerReputationScore = 50,
    [property: JsonPropertyName("sellerTrustLevel")] string SellerTrustLevel = "Standard"
);

public sealed class UpdateSellerOwnProfileDto
{
    [JsonPropertyName("identityCardNumber")]
    public string? IdentityCardNumber { get; set; }

    [JsonPropertyName("shopName")]
    public string? ShopName { get; set; }

    [JsonPropertyName("hotline")]
    public string? Hotline { get; set; }

    [JsonPropertyName("avatarUrl")]
    public string? AvatarUrl { get; set; }

    [JsonPropertyName("businessEmail")]
    public string? BusinessEmail { get; set; }

    [JsonPropertyName("pickupAddress")]
    public string? PickupAddress { get; set; }

    [JsonPropertyName("streetAddress")]
    public string? StreetAddress { get; set; }

    [JsonPropertyName("provinceId")]
    public int? ProvinceId { get; set; }

    [JsonPropertyName("districtId")]
    public int? DistrictId { get; set; }

    [JsonPropertyName("wardCode")]
    public string? WardCode { get; set; }

}

public sealed record SellerOwnProfileUpdatedResponseDto(
    [property: JsonPropertyName("shopId")] string ShopId,
    [property: JsonPropertyName("sellerId")] string SellerId,
    [property: JsonPropertyName("shopName")] string ShopName,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("message")] string Message
);

public sealed record AdminSellerListItemDto(
    [property: JsonPropertyName("sellerId")] Guid SellerId,
    [property: JsonPropertyName("userId")] Guid UserId,
    [property: JsonPropertyName("shopName")] string ShopName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("hotline")] string Hotline,
    [property: JsonPropertyName("provinceId")] int ProvinceId,
    [property: JsonPropertyName("districtId")] int DistrictId,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("warehouseReady")] bool WarehouseReady = true
);

public sealed record SellerShowcasePinnedVoucherDto(
    [property: JsonPropertyName("voucherId")] string VoucherId,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("scopeType")] string ScopeType,
    [property: JsonPropertyName("discountType")] string DiscountType,
    [property: JsonPropertyName("discountValue")] decimal DiscountValue,
    [property: JsonPropertyName("minOrderAmount")] decimal MinOrderAmount,
    [property: JsonPropertyName("maxDiscountAmount")] decimal? MaxDiscountAmount = null,
    [property: JsonPropertyName("endsAt")] string? EndsAt = null,
    [property: JsonPropertyName("badge")] string? Badge = null
);

public sealed record SellerShowcaseVoucherSectionDto(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("pinnedVouchers")] IReadOnlyList<SellerShowcasePinnedVoucherDto> PinnedVouchers
);

public sealed record SellerShowcasePinnedProductDto(
    [property: JsonPropertyName("productId")] string ProductId,
    [property: JsonPropertyName("badge")] string Badge,
    [property: JsonPropertyName("voucherCode")] string? VoucherCode = null
);

public sealed record SellerShowcaseFeaturedSectionDto(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("pinnedProducts")] IReadOnlyList<SellerShowcasePinnedProductDto> PinnedProducts
);

public sealed record SellerShowcaseAuctionSectionDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("pinnedAuctionIds")] IReadOnlyList<string> PinnedAuctionIds
);

public sealed record SellerShowcaseConfigDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("voucherSection")] SellerShowcaseVoucherSectionDto VoucherSection,
    [property: JsonPropertyName("featuredSection")] SellerShowcaseFeaturedSectionDto FeaturedSection,
    [property: JsonPropertyName("auctionSection")] SellerShowcaseAuctionSectionDto AuctionSection,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset? UpdatedAt = null
);
