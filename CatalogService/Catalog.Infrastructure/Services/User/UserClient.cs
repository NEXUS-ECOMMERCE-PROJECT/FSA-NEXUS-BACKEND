namespace Catalog.Infrastructure.Services.User;

using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Catalog.Application.Interfaces;

public sealed class UserClient : IUserClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ILogger<UserClient> _logger;

    public UserClient(HttpClient httpClient, ILogger<UserClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<UserPermissionCheckResponse?> CheckPermissionAsync(
        Guid userId,
        string action = "sell",
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        try
        {
            var url = $"api/v1/internal/users/{userId}/permission-check?action={Uri.EscapeDataString(action)}";
            var response = await _httpClient.GetAsync(url, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<UserPermissionCheckResponse>(JsonOptions, cancellationToken);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "[REST Internal User] Permission check failed for UserId: {UserId}, Action: {Action}. Status: {StatusCode}, Body: {Body}",
                userId, action, response.StatusCode, errorBody);

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[REST Internal User] Error connecting to UserService during permission check for UserId: {UserId}, Action: {Action}",
                userId, action);

            return null;
        }
    }

    public async Task<bool> PenalizeSellerAsync(
        Guid sellerId,
        int penaltyPoints,
        string reason,
        Guid referenceId,
        CancellationToken cancellationToken = default) =>
        await PenalizeSellerForReportAsync(sellerId, penaltyPoints, reason, referenceId, cancellationToken) is not null;

    public async Task<int?> PenalizeSellerForReportAsync(
        Guid sellerId,
        int penaltyPoints,
        string reason,
        Guid referenceId,
        CancellationToken cancellationToken = default)
    {
        if (sellerId == Guid.Empty)
        {
            return null;
        }

        try
        {
            var payload = new
            {
                userId = sellerId,
                targetRole = "Seller",
                violationType = "Other",
                referenceType = "Dispute",
                customScoreDeduction = penaltyPoints,
                penaltyPoints = penaltyPoints,
                reason = reason,
                referenceId = referenceId.ToString()
            };

            var response = await _httpClient.PostAsJsonAsync("api/v1/internal/users/penalties", payload, JsonOptions, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var applied = await ReadAppliedPointsAsync(response, penaltyPoints, cancellationToken);
                _logger.LogInformation(
                    "[REST Internal User] Successfully penalized seller '{SellerId}': asked {Asked} points, applied {Applied} (Reason: '{Reason}', ReferenceId: '{ReferenceId}')",
                    sellerId, penaltyPoints, applied, reason, referenceId);
                return applied;
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "[REST Internal User] Penalize seller failed for SellerId: {SellerId}. Status: {StatusCode}, Body: {Body}",
                sellerId, response.StatusCode, errorBody);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[REST Internal User] Error connecting to UserService during penalize for SellerId: {SellerId}",
                sellerId);
            return null;
        }
    }

    /// <summary>Reads the points User really deducted; falls back to the requested points when the response has no usable figure.</summary>
    private static async Task<int> ReadAppliedPointsAsync(HttpResponseMessage response, int requested, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object)
            {
                root = data;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (string.Equals(property.Name, "appliedDelta", StringComparison.OrdinalIgnoreCase)
                        && property.Value.ValueKind == JsonValueKind.Number
                        && property.Value.TryGetInt32(out var delta))
                    {
                        return Math.Abs(delta);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // fall through to the requested value
        }

        return requested;
    }

    public async Task<bool> AdjustReputationAsync(
        Guid sellerId,
        short ratingStar,
        Guid orderId,
        CancellationToken cancellationToken = default,
        Guid? partnerUserId = null,
        Guid? reviewId = null)
    {
        if (sellerId == Guid.Empty)
        {
            return false;
        }

        // Map rating stars (1-5) to reputation score delta based on UserService ReputationRules:
        // 1 star: -2, 2 stars: -1, 3 stars: 0, 4 or 5 stars: +1
        var scoreDelta = ratingStar switch
        {
            1 => -2,
            2 => -1,
            3 => 0,
            4 or 5 => 1,
            _ => 0
        };

        // Neutral 3-star reviews have no reputation effect and must not emit a synthetic OrderCompleted log.
        if (scoreDelta == 0)
        {
            return true;
        }

        try
        {
            var changeReason = ratingStar >= 4 ? "PositiveReview" : "NegativeReview";
            var referenceId = reviewId.HasValue && reviewId.Value != Guid.Empty
                ? $"product-review:{reviewId.Value:D}"
                : orderId.ToString("D");

            var payload = new
            {
                userId = sellerId,
                targetRole = "Seller",
                scoreDelta = scoreDelta,
                reason = changeReason,
                referenceType = "Order",
                orderId = orderId,
                referenceId = referenceId,
                partnerUserId = partnerUserId,
                ratingStar = ratingStar
            };

            var response = await _httpClient.PostAsJsonAsync("api/v1/internal/users/reputation-adjust", payload, JsonOptions, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "[REST Internal User] Successfully adjusted reputation for seller '{SellerId}' with {Rating} stars (ReferenceId: '{ReferenceId}')",
                    sellerId, ratingStar, referenceId);
                return true;
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "[REST Internal User] Reputation adjust failed for SellerId: {SellerId}. Status: {StatusCode}, Body: {Body}",
                sellerId, response.StatusCode, errorBody);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[REST Internal User] Error connecting to UserService during reputation adjust for SellerId: {SellerId}",
                sellerId);
            return false;
        }
    }

    public async Task<bool> SyncProductReviewReputationAsync(
        Guid sellerId,
        Guid buyerId,
        Guid productId,
        Guid orderId,
        Guid reviewId,
        short ratingStar,
        string reviewStatus,
        CancellationToken cancellationToken = default)
    {
        if (sellerId == Guid.Empty || reviewId == Guid.Empty)
        {
            return false;
        }

        try
        {
            var payload = new
            {
                sellerId = sellerId,
                buyerId = buyerId,
                productId = productId,
                orderId = orderId,
                reviewId = reviewId,
                ratingStar = ratingStar,
                status = reviewStatus
            };

            var response = await _httpClient.PostAsJsonAsync("api/v1/internal/users/product-review-reputation", payload, JsonOptions, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "[REST Internal User] Synced product review reputation for SellerId '{SellerId}', ReviewId '{ReviewId}', Status '{Status}', Rating {Rating}",
                    sellerId, reviewId, reviewStatus, ratingStar);
                return true;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogWarning(
                    "[REST Internal User] Endpoint api/v1/internal/users/product-review-reputation returned 404 for ReviewId '{ReviewId}'. Falling back when applicable.",
                    reviewId);

                if (string.Equals(reviewStatus, "Published", StringComparison.OrdinalIgnoreCase) && ratingStar != 3)
                {
                    return await AdjustReputationAsync(
                        sellerId,
                        ratingStar,
                        orderId,
                        cancellationToken,
                        partnerUserId: buyerId,
                        reviewId: reviewId);
                }

                return false;
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "[REST Internal User] Product review reputation sync failed for SellerId: {SellerId}, ReviewId: {ReviewId}. Status: {StatusCode}, Body: {Body}",
                sellerId, reviewId, response.StatusCode, errorBody);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[REST Internal User] Error connecting to UserService during product review reputation sync for SellerId: {SellerId}, ReviewId: {ReviewId}",
                sellerId, reviewId);
            return false;
        }
    }
}

