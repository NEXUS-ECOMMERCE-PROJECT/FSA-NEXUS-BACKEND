namespace User.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using User.Api.Common;
using User.Api.Controllers;
using User.Application.Services.Admin;
using User.Domain.Entities;
using User.Domain.Enums;
using User.Application.Common.Models;
using User.Infrastructure.Persistence;
using Xunit;
using Microsoft.AspNetCore.Mvc.Filters;
using User.Api.Filters;
using User.Application.Services.Reputation;

public sealed class AdminUsersControllerRestTests
{
    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"admin_controller_test_db_{Guid.NewGuid():N}")
            .Options;

        return new AppDbContext(options);
    }

    [Fact]
    public async Task CreateUser_ValidRequest_Returns201Created()
    {
        using var dbContext = CreateInMemoryDbContext();
        dbContext.Roles.Add(new Role
        {
            Id = Guid.NewGuid(),
            RoleCode = RoleType.SupportStaff,
            RoleName = "Support Staff"
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new CreateAdminUserDto
        {
            Email = "new.staff@nexus.local",
            Password = "StaffPassword123!",
            FirstName = "Van",
            LastName = "Nguyen",
            PhoneNumber = "0909999999",
            RoleCodes = new List<string> { "staff" }
        };

        var result = await controller.CreateUser(request, CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status201Created, objectResult.StatusCode);

        var response = Assert.IsType<AdminUserCreatedResponseDto>(objectResult.Value);
        Assert.NotNull(response);
        Assert.Equal("new.staff@nexus.local", response.Email);
        Assert.Contains("support staff", response.Roles);
    }

    [Fact]
    public async Task CreateUser_WithoutCallerIdentity_Returns401Unauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var httpContext = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new CreateAdminUserDto
        {
            Email = "noheader.staff@nexus.local",
            Password = "StaffPassword123!",
            FirstName = "Nam",
            LastName = "Le"
        };

        var result = await controller.CreateUser(request, CancellationToken.None);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, objectResult.StatusCode);
        Assert.Empty(dbContext.Users);
    }

    [Fact]
    public async Task ListUsers_ValidQuery_Returns200OkWithPagedResult()
    {
        using var dbContext = CreateInMemoryDbContext();
        dbContext.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = "listed.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Van",
            LastName = "Nguyen",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var httpContext = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.ListUsers(new PageQuery { Page = 1, PageSize = 10 }, keyword: null, role: null, status: null, cancellationToken: CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var pagedResult = Assert.IsType<PagedData<AdminUserListItemDto>>(okResult.Value);
        Assert.Equal(1, pagedResult.Pagination.TotalCount);
        Assert.Single(pagedResult.Items);
        Assert.Equal("listed.user@nexus.local", pagedResult.Items[0].Email);
    }

    [Fact]
    public async Task ListUsers_WithUserIdFilter_ReturnsMatchingUserOnly()
    {
        using var dbContext = CreateInMemoryDbContext();
        var targetId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        dbContext.Users.AddRange(
            new User
            {
                Id = targetId,
                Email = "target.listed@nexus.local",
                PasswordHash = "hash",
                FirstName = "Target",
                LastName = "User",
                Status = UserStatus.Active
            },
            new User
            {
                Id = otherId,
                Email = "other.listed@nexus.local",
                PasswordHash = "hash",
                FirstName = "Other",
                LastName = "User",
                Status = UserStatus.Active
            }
        );
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var result = await controller.ListUsers(
            new PageQuery { Page = 1, PageSize = 10 },
            keyword: null,
            role: null,
            status: null,
            userId: targetId,
            cancellationToken: CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        var pagedResult = Assert.IsType<PagedData<AdminUserListItemDto>>(okResult.Value);
        Assert.Equal(1, pagedResult.Pagination.TotalCount);
        Assert.Single(pagedResult.Items);
        Assert.Equal(targetId.ToString(), pagedResult.Items[0].Id);
    }

    [Fact]
    public async Task GetUserDetail_ValidUserId_Returns200OkWithData()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "detail.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Hoang",
            LastName = "Le",
            Status = UserStatus.Active
        });
        dbContext.ReputationScores.Add(new ReputationScore
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CurrentScore = 65,
            TrustLevel = TrustLevel.Good,
            SellerScore = 70,
            SellerTrustLevel = TrustLevel.Good
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var httpContext = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var result = await controller.GetUserDetail(userId, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var detail = Assert.IsType<AdminUserDetailDto>(okResult.Value);
        Assert.NotNull(detail);
        Assert.Equal(userId.ToString(), detail.Id);
        Assert.Equal("detail.user@nexus.local", detail.Email);
        Assert.Equal("Hoang Le", detail.DisplayName);
        Assert.Equal(65, detail.ReputationScore);
        Assert.Equal("Good", detail.TrustLevel);
        Assert.Equal(70, detail.SellerReputationScore);
        Assert.Equal("Good", detail.SellerTrustLevel);
    }

    [Fact]
    public async Task UpdateUser_ValidPayload_Returns200OkWithUpdatedData()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "update.controller@nexus.local",
            PasswordHash = "hash",
            FirstName = "Van",
            LastName = "Nguyen",
            PhoneNumber = "0901234567",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new UpdateAdminUserDto
        {
            FirstName = "Van Updated",
            LastName = "Nguyen Updated",
            PhoneNumber = "0909999888",
            Status = "ACTIVE",
            Reason = "Admin correction per request"
        };

        var result = await controller.UpdateUser(userId, request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var response = Assert.IsType<AdminUserUpdatedResponseDto>(okResult.Value);
        Assert.NotNull(response);
        Assert.Equal(userId.ToString(), response.Id);
        Assert.Equal("Van Updated", response.FirstName);
        Assert.Equal("Nguyen Updated", response.LastName);
        Assert.Equal("0909999888", response.PhoneNumber);
        Assert.Equal("Active", response.Status);
        Assert.Equal(adminId.ToString(), response.UpdatedBy);
    }

    [Fact]
    public async Task DeleteUser_ValidPayload_Returns204NoContent()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "delete.controller@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new DeleteAdminUserDto
        {
            Reason = "User requested account termination"
        };

        var result = await controller.DeleteUser(userId, request, CancellationToken.None);

        var noContentResult = Assert.IsType<NoContentResult>(result);
        Assert.Equal(StatusCodes.Status204NoContent, noContentResult.StatusCode);

        var deletedDbUser = await dbContext.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        Assert.True(deletedDbUser.IsDeleted);
        Assert.Equal(UserStatus.Deleted, deletedDbUser.Status);
    }

    [Fact]
    public async Task BanUser_ValidRequest_Returns200Ok()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "ban.target@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new BanAdminUserDto
        {
            Reason = "Fraudulent bidding activity"
        };

        var result = await controller.BanUser(userId, request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var response = Assert.IsType<AdminUserBannedResponseDto>(okResult.Value);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("Banned", response.Status);
        Assert.Equal("Fraudulent bidding activity", response.BanReason);
    }

    [Fact]
    public async Task BanUser_MissingAuth_ReturnsUnauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var request = new BanAdminUserDto { Reason = "Some reason" };

        var result = await controller.BanUser(Guid.NewGuid(), request, CancellationToken.None);

        var unauthorizedResult = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthorizedResult.StatusCode);
    }

    [Fact]
    public async Task UnbanUser_ValidRequest_Returns200Ok()
    {
        using var dbContext = CreateInMemoryDbContext();
        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "unban.target@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Banned,
            EmailVerifiedAt = DateTimeOffset.UtcNow,
            BannedAt = DateTimeOffset.UtcNow.AddDays(-1),
            BanReason = "Previous ban",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new UnbanAdminUserDto
        {
            Reason = "Appeal approved"
        };

        var result = await controller.UnbanUser(userId, request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var response = Assert.IsType<AdminUserUnbannedResponseDto>(okResult.Value);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("Active", response.Status);
    }

    [Fact]
    public async Task UnbanUser_MissingAuth_ReturnsUnauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance);

        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var result = await controller.UnbanUser(Guid.NewGuid(), null, CancellationToken.None);

        var unauthorizedResult = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthorizedResult.StatusCode);
    }
    [Fact]
    public void AdminControllers_HaveStrictAdminRoleAttribute()
    {
        var usersAttr = Attribute.GetCustomAttribute(typeof(AdminUsersController), typeof(RequireRoleAttribute)) as RequireRoleAttribute;
        Assert.NotNull(usersAttr);

        var rolesAttr = Attribute.GetCustomAttribute(typeof(AdminRolesController), typeof(RequireRoleAttribute)) as RequireRoleAttribute;
        Assert.NotNull(rolesAttr);
    }

    [Fact]
    public void RequireRoleAttribute_WhenRoleIsStaffAndAdminRequired_ReturnsForbidden()
    {
        var filter = new RequireRoleAttribute("admin");
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = Guid.NewGuid().ToString();
        httpContext.Request.Headers["x-user-roles"] = "staff";

        var actionContext = new ActionContext(httpContext, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var filterContext = new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());

        filter.OnAuthorization(filterContext);

        Assert.NotNull(filterContext.Result);
        var objResult = Assert.IsType<ObjectResult>(filterContext.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objResult.StatusCode);
    }

    [Fact]
    public void RequireRoleAttribute_WhenRoleIsAdminAndAdminRequired_AllowsAccess()
    {
        var filter = new RequireRoleAttribute("admin");
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = Guid.NewGuid().ToString();
        httpContext.Request.Headers["x-user-roles"] = "admin";

        var actionContext = new ActionContext(httpContext, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var filterContext = new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());

        filter.OnAuthorization(filterContext);

        Assert.Null(filterContext.Result);
    }

    [Fact]
    public async Task AdjustUserReputation_ValidSellerRequest_Returns200OkWithAdjustReputationResponse()
    {
        using var dbContext = CreateInMemoryDbContext();
        var sellerRole = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" };
        dbContext.Roles.Add(sellerRole);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "adjust.rep@nexus.local",
            PasswordHash = "hash",
            FirstName = "Van",
            LastName = "Nguyen",
            Status = UserStatus.Active,
            RoleId = sellerRole.Id,
            Role = sellerRole,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);

        var repScore = new ReputationScore
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CurrentScore = 50,
            TrustLevel = TrustLevel.Standard,
            SellerScore = 60,
            SellerTrustLevel = TrustLevel.Standard
        };
        dbContext.ReputationScores.Add(repScore);
        await dbContext.SaveChangesAsync();

        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var reputationService = new ReputationService(dbContext, NullLogger<ReputationService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance, reputationService);

        var adminId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["x-user-id"] = adminId.ToString();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new AdjustReputationRequest
        {
            TargetRole = TargetRole.Seller,
            ScoreDelta = 15,
            Reason = "Admin adjustment: Excellent auction fulfillment record"
        };

        var result = await controller.AdjustUserReputation(userId, request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);

        var response = Assert.IsType<AdjustReputationResponse>(okResult.Value);
        Assert.Equal(userId, response.UserId);
        Assert.Equal("Seller", response.TargetRole);
        Assert.Equal(60, response.PreviousScore);
        Assert.Equal(75, response.NewScore);
        Assert.Equal(15, response.AppliedDelta);
        Assert.Equal("Good", response.NewTrustLevel);
    }

    [Fact]
    public async Task AdjustUserReputation_MissingCallerIdentity_Returns401Unauthorized()
    {
        using var dbContext = CreateInMemoryDbContext();
        var adminService = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);
        var reputationService = new ReputationService(dbContext, NullLogger<ReputationService>.Instance);
        var controller = new AdminUsersController(adminService, NullLogger<AdminUsersController>.Instance, reputationService);

        var httpContext = new DefaultHttpContext();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        var request = new AdjustReputationRequest
        {
            TargetRole = TargetRole.Buyer,
            ScoreDelta = 5,
            Reason = "Some valid adjustment reason"
        };

        var result = await controller.AdjustUserReputation(Guid.NewGuid(), request, CancellationToken.None);

        var unauthorizedResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthorizedResult.StatusCode);
    }
}