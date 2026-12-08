namespace User.Tests;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using User.Api.Common;
using User.Api.Controllers;
using User.Api.Filters;
using User.Application.Interfaces;
using User.Application.Models;
using User.Application.Services.Seller;
using User.Domain.Entities;
using User.Domain.Enums;
using User.Domain.Exceptions;
using User.Application.Common.Models;
using User.Infrastructure.Persistence;
using Xunit;

public sealed class SellerControllerRestTests
{
    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"seller_controller_test_db_{Guid.NewGuid():N}")
            .Options;

        return new AppDbContext(options);
    }

    private sealed class NoOpFulfillmentServiceClient : IFulfillmentServiceClient
    {
        public Task<LocationCheck> ValidateLocationAsync(int provinceId, int districtId, string wardCode, CancellationToken cancellationToken = default) =>
            Task.FromResult(LocationCheck.Confirmed());

        public Task<bool> CreateWarehouseAsync(Guid sellerId, Guid userId, string shopName, string contactName, string contactPhone, string pickupAddress, int provinceId, int districtId, string wardCode, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> UpdateWarehouseAsync(Guid sellerId, string shopName, string contactPhone, string pickupAddress, int provinceId, int districtId, string wardCode, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteWarehouseBySellerIdAsync(Guid sellerId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class NoOpRedisOtpService : IRedisOtpService
    {
        public readonly ConcurrentDictionary<string, string> Drafts = new(StringComparer.OrdinalIgnoreCase);
        public readonly ConcurrentDictionary<string, OtpEntry> Otps = new(StringComparer.OrdinalIgnoreCase);

        public Task SaveOtpAsync(string email, string code, TimeSpan validityDuration, TimeSpan retentionDuration, string purpose = "registration")
        {
            Otps[$"{purpose}:{email}"] = new OtpEntry
            {
                Code = code,
                Email = email,
                Status = OtpStatus.Active,
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.Add(validityDuration)
            };
            return Task.CompletedTask;
        }

        public Task<OtpEntry?> GetOtpAsync(string email, string purpose = "registration")
        {
            Otps.TryGetValue($"{purpose}:{email}", out var entry);
            return Task.FromResult(entry);
        }

        public Task MarkOtpConsumedAsync(string email, string purpose = "registration")
        {
            if (Otps.TryGetValue($"{purpose}:{email}", out var entry))
            {
                entry.Status = OtpStatus.Consumed;
            }
            return Task.CompletedTask;
        }

        public Task InvalidateExistingOtpsAsync(string email, string purpose = "registration")
        {
            Otps.TryRemove($"{purpose}:{email}", out _);
            return Task.CompletedTask;
        }

        public Task<int> IncrementLoginAttemptsAsync(string identifier, TimeSpan window) => Task.FromResult(1);
        public Task<bool> IsAccountLockedAsync(string identifier) => Task.FromResult(false);
        public Task LockAccountAsync(string identifier, TimeSpan duration) => Task.CompletedTask;
        public Task ResetLoginAttemptsAsync(string identifier) => Task.CompletedTask;

        public Task SaveDraftAsync(string key, string data, TimeSpan duration)
        {
            Drafts[key] = data;
            return Task.CompletedTask;
        }

        public Task<string?> GetDraftAsync(string key)
        {
            Drafts.TryGetValue(key, out var data);
            return Task.FromResult(data);
        }

        public Task<string?> GetAndDeleteDraftAsync(string key)
        {
            Drafts.TryRemove(key, out var data);
            return Task.FromResult(data);
        }
    }

    private static SellerService CreateSellerService(AppDbContext dbContext, IRedisOtpService? otp = null, IFulfillmentServiceClient? fulfillment = null) =>
        new(dbContext, otp ?? new NoOpRedisOtpService(), null, fulfillment ?? new NoOpFulfillmentServiceClient(), NullLogger<SellerService>.Instance);

    [Fact]
    public async Task RegisterSeller_ValidRequest_Returns201Created()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "seller_candidate@nexus.local",
            PasswordHash = "hash",
            FirstName = "Minh",
            LastName = "Tran",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new CreateSellerRegistrationDto
        {
            ShopName = "Minh Shop",
            BusinessEmail = "minh@shop.local",
            Hotline = "+84911223344",
            IdentityCardNumber = "079201009999",
            PickupAddress = "123 Le Duan, D1, HCMC",
            ProvinceId = 202,
            DistrictId = 1442,
            WardCode = "20101"
        };

        var result = await controller.RegisterSeller(request, CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status201Created, objectResult.StatusCode);

        var responseDto = Assert.IsType<SellerRegistrationResponseDto>(objectResult.Value);
        Assert.Equal("OTP_VERIFICATION_REQUIRED", responseDto.Status);
        Assert.Equal("minh@shop.local", responseDto.BusinessEmail);
        Assert.Equal("VERIFY_OTP_VIA_POST_/api/v1/sellers/otp/verify", responseDto.NextStep);
    }

    [Fact]
    public async Task VerifySellerOtp_ValidOtp_Returns200Ok()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "verify_seller@nexus.local",
            PasswordHash = "hash",
            FirstName = "Minh",
            LastName = "Tran",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var otpService = new NoOpRedisOtpService();
        var sellerService = CreateSellerService(dbContext, otpService);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        // Step 1: Register (saves draft + OTP)
        var regRequest = new CreateSellerRegistrationDto
        {
            ShopName = "Green Leaf Store",
            BusinessEmail = "greenleaf@shop.local",
            Hotline = "+84911223344",
            IdentityCardNumber = "079201008888",
            PickupAddress = "456 Nguyen Hue, D1",
            ProvinceId = 202,
            DistrictId = 1442,
            WardCode = "20101"
        };
        await controller.RegisterSeller(regRequest, CancellationToken.None);

        var savedOtp = await otpService.GetOtpAsync("greenleaf@shop.local", "seller_registration");
        Assert.NotNull(savedOtp);

        // Step 2: Verify OTP
        var verifyDto = new VerifySellerOtpDto
        {
            BusinessEmail = "greenleaf@shop.local",
            OtpCode = savedOtp.Code
        };

        var result = await controller.VerifySellerOtp(verifyDto, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var verifyResp = Assert.IsType<VerifySellerOtpResponseDto>(okResult.Value);
        Assert.Equal("Pending", verifyResp.Status);
        Assert.Equal("Green Leaf Store", verifyResp.ShopName);
    }

    [Fact]
    public async Task RegisterSeller_MissingUserIdHeader_Returns400BadRequest()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var request = new CreateSellerRegistrationDto
        {
            ShopName = "Minh Shop",
            BusinessEmail = "minh@shop.local",
            Hotline = "+84911223344",
            IdentityCardNumber = "079201009999"
        };

        var result = await controller.RegisterSeller(request, CancellationToken.None);

        var unauthorizedResult = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.NotNull(unauthorizedResult.Value);
    }

    [Fact]
    public async Task RegisterSeller_InvalidUserIdHeader_Returns401Unauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = "not-a-valid-guid";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new CreateSellerRegistrationDto
        {
            ShopName = "Minh Shop",
            BusinessEmail = "minh@shop.local",
            Hotline = "+84911223344",
            IdentityCardNumber = "079201009999"
        };

        var result = await controller.RegisterSeller(request, CancellationToken.None);

        var unauthorizedResult = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.NotNull(unauthorizedResult.Value);
    }

    [Fact]
    public async Task ListSellerRegistrations_Returns200Ok_WithPagedResult()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerService = CreateSellerService(dbContext);
        var controller = new AdminSellerRegistrationsController(sellerService, NullLogger<AdminSellerRegistrationsController>.Instance);

        var result = await controller.ListSellerRegistrations(new PageQuery { Page = 1, PageSize = 20 }, null, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var pagedResult = Assert.IsType<PagedData<AdminSellerRegistrationItemDto>>(okResult.Value);
        Assert.NotNull(pagedResult);
    }

    [Fact]
    public async Task GetSellerRequestDetails_Returns200Ok_WithDetailsDto()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "detail_applicant@nexus.local",
            PasswordHash = "hash",
            FirstName = "Nguyen",
            LastName = "Van A",
            PhoneNumber = "0987654321",
            IdentifyNumber = "123456789012",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var regId = Guid.NewGuid();
        var profile = new SellerProfile
        {
            Id = regId,
            UserId = userId,
            ShopName = "Tech Gadget Store",
            BusinessEmail = "biz@techstore.local",
            Hotline = "0987654321",
            IdCardFrontUrl = "https://cdn.example.com/front.jpg",
            IdCardBackUrl = "https://cdn.example.com/back.jpg",
            BusinessLicenseUrl = "https://cdn.example.com/license.pdf",
            PickupAddress = "123 Main St, District 1, HCMC",
            ProvinceId = 202,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Pending
        };
        dbContext.SellerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new AdminSellerRegistrationsController(sellerService, NullLogger<AdminSellerRegistrationsController>.Instance);

        var result = await controller.GetSellerRequestDetails(regId, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SellerRegistrationDetailsDto>(okResult.Value);
        Assert.Equal(regId.ToString(), response.RegistrationId);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("Tech Gadget Store", response.ShopName);
        Assert.Equal("Nguyen Van A", response.ApplicantName);
        Assert.Equal("detail_applicant@nexus.local", response.ApplicantEmail);
        Assert.Equal("0987654321", response.ApplicantPhone);
        Assert.Equal("123456789012", response.IdentityCardNumber);
        Assert.Equal("https://cdn.example.com/front.jpg", response.IdCardFrontUrl);
        Assert.Equal("https://cdn.example.com/back.jpg", response.IdCardBackUrl);
        Assert.Equal("https://cdn.example.com/license.pdf", response.BusinessLicenseUrl);
        Assert.Equal("123 Main St, District 1, HCMC", response.PickupAddress);
        Assert.Equal(202, response.ProvinceId);
        Assert.Equal(1442, response.DistrictId);
        Assert.Equal("20101", response.WardCode);
        Assert.Equal("Pending", response.Status);
    }

    [Fact]
    public async Task ApproveSellerRegistration_Returns200Ok_WithApprovalResponse()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "pending@nexus.local",
            PasswordHash = "hash",
            FirstName = "Van",
            LastName = "A",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var regId = Guid.NewGuid();
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = regId,
            UserId = userId,
            ShopName = "Test Shop To Approve",
            Hotline = "0901234567",
            PickupAddress = "Address 1",
            ProvinceId = 1,
            DistrictId = 1,
            WardCode = "01",
            Status = SellerProfileStatus.Pending
        });
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new AdminSellerRegistrationsController(sellerService, NullLogger<AdminSellerRegistrationsController>.Instance);

        var staffId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = staffId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.ApproveSellerRegistration(regId, new ApproveSellerRegistrationDto { Note = "Approved" }, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<ApproveSellerRegistrationResponseDto>(okResult.Value);
        Assert.Equal("Approved", response.Status);
        Assert.Equal(regId.ToString(), response.RegistrationId);
    }

    [Fact]
    public async Task RejectSellerRegistration_Returns200Ok_WithRejectionResponse()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "reject_candidate@nexus.local",
            PasswordHash = "hash",
            FirstName = "Van",
            LastName = "A",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var regId = Guid.NewGuid();
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = regId,
            UserId = userId,
            ShopName = "Test Shop To Reject",
            Hotline = "0901234567",
            PickupAddress = "Address 1",
            ProvinceId = 1,
            DistrictId = 1,
            WardCode = "01",
            Status = SellerProfileStatus.Pending
        });
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new AdminSellerRegistrationsController(sellerService, NullLogger<AdminSellerRegistrationsController>.Instance);

        var staffId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = staffId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.RejectSellerRegistration(regId, new RejectSellerRegistrationDto { RejectionReason = "Invalid business license" }, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<RejectSellerRegistrationResponseDto>(okResult.Value);
        Assert.Equal("Rejected", response.Status);
        Assert.Equal("Invalid business license", response.RejectionReason);
    }

    [Fact]
    public async Task GetSellerOwnProfile_ValidUserId_Returns200OkWithData()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "seller_me@nexus.local",
            PasswordHash = "hash",
            FirstName = "Hoang",
            LastName = "Le",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var sellerProfile = new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShopName = "Hoang Audio Store",
            Hotline = "+84909112233",
            PickupAddress = "99 Tran Hung Dao, District 5, HCMC",
            ProvinceId = 202,
            DistrictId = 1444,
            WardCode = "20202",
            Status = SellerProfileStatus.Approved
        };
        dbContext.SellerProfiles.Add(sellerProfile);
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.GetSellerOwnProfile(CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SellerOwnProfileResponseDto>(okResult.Value);
        Assert.Equal(sellerProfile.Id.ToString(), response.SellerId);
        Assert.Equal("Hoang Audio Store", response.ShopName);
        Assert.Equal("+84909112233", response.Hotline);
        Assert.Equal("Approved", response.Status);
    }

    [Fact]
    public async Task GetSellerOwnProfile_MissingOrInvalidUserId_Returns400BadRequest()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = "invalid-uuid";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.GetSellerOwnProfile(CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task UpdateSellerOwnProfile_ValidPayload_Returns200Ok()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "seller_patch@nexus.local",
            PasswordHash = "hash",
            FirstName = "An",
            LastName = "Vo",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var sellerProfile = new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShopName = "An Vo Electronics",
            Hotline = "+84900111222",
            PickupAddress = "100 Pasteur, D1, HCMC",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Approved
        };
        dbContext.SellerProfiles.Add(sellerProfile);
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var updateDto = new UpdateSellerOwnProfileDto
        {
            ShopName = "An Vo Gaming & Gear",
            Hotline = "+84900999888",
            PickupAddress = "200 Hai Ba Trung, D1, HCMC"
        };

        var result = await controller.UpdateSellerOwnProfile(updateDto, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<SellerOwnProfileUpdatedResponseDto>(okResult.Value);
        Assert.Equal(sellerProfile.Id.ToString(), response.ShopId);
        Assert.Equal(sellerProfile.Id.ToString(), response.SellerId);
        Assert.Equal("An Vo Gaming & Gear", response.ShopName);
    }

    [Fact]
    public async Task UpdateSellerOwnProfile_MissingOrInvalidUserId_Returns401Unauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = "invalid-uuid";
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.UpdateSellerOwnProfile(new UpdateSellerOwnProfileDto { ShopName = "Test" }, CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task GetPublicSellerProfile_ApprovedShopExists_Returns200OkWithPublicData()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "public_seller_controller@test.com",
            FirstName = "Public",
            LastName = "User",
            PasswordHash = "hash",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var shopId = Guid.NewGuid();
        var sellerProfile = new SellerProfile
        {
            Id = shopId,
            UserId = userId,
            ShopName = "Nexus Official Store",
            Hotline = "0901234567",
            PickupAddress = "123 Cầu Giấy, Hà Nội",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Approved
        };
        dbContext.SellerProfiles.Add(sellerProfile);
        await dbContext.SaveChangesAsync();

        var sellerService = CreateSellerService(dbContext);
        var controller = new SellerController(sellerService, NullLogger<SellerController>.Instance);

        var result = await controller.GetPublicSellerProfile(shopId, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<PublicSellerProfileResponseDto>(okResult.Value);
        Assert.Equal(shopId.ToString(), response.ShopId);
        Assert.Equal(userId.ToString(), response.SellerId);
        Assert.Equal("Nexus Official Store", response.ShopName);
        Assert.Equal("0901234567", response.Hotline);
    }
    [Fact]
    public void AdminSellerRegistrationsController_HasStrictStaffRoleAttribute()
    {
        var attr = Attribute.GetCustomAttribute(typeof(AdminSellerRegistrationsController), typeof(RequireRoleAttribute)) as RequireRoleAttribute;
        Assert.NotNull(attr);
    }

    [Fact]
    public void RequireRoleAttribute_WhenRoleIsStaffAndStaffRequired_AllowsAccess()
    {
        var filter = new RequireRoleAttribute("staff");
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = Guid.NewGuid().ToString();
        httpContext.Request.Headers["x-user-roles"] = "staff";

        var actionContext = new ActionContext(httpContext, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var filterContext = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionContext, new System.Collections.Generic.List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>());

        filter.OnAuthorization(filterContext);

        Assert.Null(filterContext.Result);
    }

    [Fact]
    public void RequireRoleAttribute_WhenRoleIsAdminAndStaffRequired_ReturnsForbidden()
    {
        var filter = new RequireRoleAttribute("staff");
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = Guid.NewGuid().ToString();
        httpContext.Request.Headers["x-user-roles"] = "admin";

        var actionContext = new ActionContext(httpContext, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var filterContext = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionContext, new System.Collections.Generic.List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>());

        filter.OnAuthorization(filterContext);

        Assert.NotNull(filterContext.Result);
        var objResult = Assert.IsType<ObjectResult>(filterContext.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objResult.StatusCode);
    }

    [Fact]
    public async Task GetSellerOwnShowcase_WhenUnconfigured_Returns200WithDefaults()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "showcase_default@test.com",
            FirstName = "Shop",
            LastName = "Owner",
            PasswordHash = "hash",
            Status = UserStatus.Active
        });
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShopName = "Default Showcase Shop",
            Hotline = "0901234567",
            PickupAddress = "123 Cau Giay",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Approved
        });
        await dbContext.SaveChangesAsync();

        var controller = new SellerController(CreateSellerService(dbContext), NullLogger<SellerController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        controller.HttpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.HttpContext.Request.Headers["x-user-roles"] = "seller";

        var result = await controller.GetSellerOwnShowcase(CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<SellerShowcaseConfigDto>(okResult.Value);
        Assert.True(dto.Enabled);
        Assert.Empty(dto.VoucherSection.PinnedVouchers);
        Assert.Empty(dto.FeaturedSection.PinnedProducts);
        Assert.Equal("AUTO_TODAY", dto.AuctionSection.Mode);
        Assert.Null(dto.UpdatedAt);
    }

    [Fact]
    public async Task UpdateAndGetPublicShowcase_ValidPayload_PersistsAndReturnsConfig()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var shopId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "showcase_save@test.com",
            FirstName = "Shop",
            LastName = "Owner",
            PasswordHash = "hash",
            Status = UserStatus.Active
        });
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = shopId,
            UserId = userId,
            ShopName = "Saved Showcase Shop",
            Hotline = "0901234567",
            PickupAddress = "123 Cau Giay",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Approved
        });
        await dbContext.SaveChangesAsync();

        var controller = new SellerController(CreateSellerService(dbContext), NullLogger<SellerController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        controller.HttpContext.Request.Headers["x-user-id"] = userId.ToString();
        controller.HttpContext.Request.Headers["x-user-roles"] = "seller";

        var request = new UpdateSellerShowcaseDto
        {
            Enabled = true,
            VoucherSection = new SellerShowcaseVoucherSectionDto(
                "Săn mã độc quyền",
                "Áp dụng toàn gian hàng",
                new[]
                {
                    new SellerShowcasePinnedVoucherDto(
                        "v-1",
                        "SHOP20",
                        "Giảm 20k",
                        "Shop",
                        "FixedAmount",
                        20000m,
                        100000m,
                        null,
                        null,
                        "hot")
                }),
            FeaturedSection = new SellerShowcaseFeaturedSectionDto(
                "Sản phẩm nổi bật",
                new[]
                {
                    new SellerShowcasePinnedProductDto("p-1", "bestseller", "SHOP20")
                }),
            AuctionSection = new SellerShowcaseAuctionSectionDto(
                true,
                "Đấu giá hôm nay",
                "Phiên đặc biệt",
                "pinned",
                new[] { "a-1" })
        };

        var updateResult = await controller.UpdateSellerOwnShowcase(request, CancellationToken.None);
        var updateOk = Assert.IsType<OkObjectResult>(updateResult);
        var saved = Assert.IsType<SellerShowcaseConfigDto>(updateOk.Value);
        Assert.NotNull(saved.UpdatedAt);
        Assert.Equal("HOT", saved.VoucherSection.PinnedVouchers[0].Badge);
        Assert.Equal("BESTSELLER", saved.FeaturedSection.PinnedProducts[0].Badge);
        Assert.Equal("PINNED", saved.AuctionSection.Mode);

        var publicByShop = Assert.IsType<OkObjectResult>(await controller.GetPublicSellerShowcase(shopId, CancellationToken.None));
        var publicByShopDto = Assert.IsType<SellerShowcaseConfigDto>(publicByShop.Value);
        Assert.Equal("Săn mã độc quyền", publicByShopDto.VoucherSection.Title);
        Assert.Single(publicByShopDto.FeaturedSection.PinnedProducts);

        var publicByUser = Assert.IsType<OkObjectResult>(await controller.GetPublicSellerShowcase(userId, CancellationToken.None));
        var publicByUserDto = Assert.IsType<SellerShowcaseConfigDto>(publicByUser.Value);
        Assert.Single(publicByUserDto.AuctionSection.PinnedAuctionIds);
    }

    [Fact]
    public async Task UpdateSellerOwnShowcase_MoreThanSixPinnedProducts_ThrowsValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "showcase_limit@test.com",
            FirstName = "Shop",
            LastName = "Owner",
            PasswordHash = "hash",
            Status = UserStatus.Active
        });
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShopName = "Limit Showcase Shop",
            Hotline = "0901234567",
            PickupAddress = "123 Cau Giay",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Approved
        });
        await dbContext.SaveChangesAsync();

        var service = CreateSellerService(dbContext);
        var request = new UpdateSellerShowcaseDto
        {
            Enabled = true,
            FeaturedSection = new SellerShowcaseFeaturedSectionDto(
                "Nổi bật",
                System.Linq.Enumerable.Range(1, 7)
                    .Select(i => new SellerShowcasePinnedProductDto($"p-{i}", "SALE", null))
                    .ToList())
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.UpdateSellerOwnShowcaseAsync(userId, request, CancellationToken.None));
        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    [Fact]
    public async Task GetPublicSellerShowcase_PendingShop_ThrowsNotFound()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        var shopId = Guid.NewGuid();
        dbContext.Users.Add(new Domain.Entities.User
        {
            Id = userId,
            Email = "showcase_pending@test.com",
            FirstName = "Shop",
            LastName = "Owner",
            PasswordHash = "hash",
            Status = UserStatus.Active
        });
        dbContext.SellerProfiles.Add(new SellerProfile
        {
            Id = shopId,
            UserId = userId,
            ShopName = "Pending Showcase Shop",
            Hotline = "0901234567",
            PickupAddress = "123 Cau Giay",
            ProvinceId = 201,
            DistrictId = 1442,
            WardCode = "20101",
            Status = SellerProfileStatus.Pending
        });
        await dbContext.SaveChangesAsync();

        var service = CreateSellerService(dbContext);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.GetPublicSellerShowcaseAsync(shopId, CancellationToken.None));
        Assert.Equal(404, ex.StatusCode);
    }
}