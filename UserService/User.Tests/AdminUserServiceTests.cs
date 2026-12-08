namespace User.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using User.Application.Services.Admin;
using User.Domain.Entities;
using User.Domain.Enums;
using User.Domain.Exceptions;
using User.Application.Common.Models;
using User.Infrastructure.Persistence;
using Xunit;

public sealed class AdminUserServiceTests
{
    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"admin_user_test_db_{Guid.NewGuid():N}")
            .Options;

        return new AppDbContext(options);
    }

    private static async Task SeedSystemRolesAsync(AppDbContext dbContext)
    {
        if (!await dbContext.Roles.AnyAsync())
        {
            dbContext.Roles.AddRange(
                new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" },
                new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" },
                new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" },
                new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Admin, RoleName = "Administrator" }
            );
            await dbContext.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task CreateUserAsync_ValidSupportStaff_Success()
    {
        using var dbContext = CreateInMemoryDbContext();
        await SeedSystemRolesAsync(dbContext);
        dbContext.SystemConfigs.Add(new SystemConfig
        {
            ConfigKey = "DEFAULT_REPUTATION_SCORE",
            ConfigValue = "45",
            DataType = ConfigDataType.Int
        });
        await dbContext.SaveChangesAsync();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var adminId = Guid.NewGuid();
        var dto = new CreateAdminUserDto
        {
            Email = "staff.test@nexus.local",
            Password = "StaffPassword123!",
            FirstName = "Van",
            LastName = "Nguyen",
            PhoneNumber = "0901234567",
            RoleCodes = new List<string> { "staff" }
        };

        var response = await service.CreateUserAsync(dto, adminId, CancellationToken.None);

        Assert.NotNull(response);
        Assert.True(Guid.TryParse(response.UserId, out var userId));
        Assert.Equal("staff.test@nexus.local", response.Email);
        Assert.Contains("support staff", response.Roles);
        Assert.Equal("Active", response.Status);

        // Verify User entity in DB
        var user = await dbContext.Users.FindAsync(userId);
        Assert.NotNull(user);
        Assert.Equal("staff.test@nexus.local", user.Email);
        Assert.Equal("Van", user.FirstName);
        Assert.Equal("Nguyen", user.LastName);
        Assert.Equal("0901234567", user.PhoneNumber);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.NotNull(user.EmailVerifiedAt);

        // Verify password is hashed with BCrypt
        Assert.NotEqual("StaffPassword123!", user.PasswordHash);
        Assert.True(BCrypt.Net.BCrypt.Verify("StaffPassword123!", user.PasswordHash));

        // Verify User.RoleId
        var createdUser = await dbContext.Users.FindAsync(userId);
        Assert.NotNull(createdUser);
        var staffRole = await dbContext.Roles.FirstAsync(r => r.RoleCode == RoleType.SupportStaff);
        Assert.Equal(staffRole.Id, createdUser.RoleId);

        // Verify ReputationScore initialized
        var repScore = await dbContext.ReputationScores.FirstOrDefaultAsync(r => r.UserId == userId);
        Assert.NotNull(repScore);
        Assert.Equal(45, repScore.CurrentScore);
        Assert.Equal(TrustLevel.Probation, repScore.TrustLevel);

        // Verify AuditLog
        var audit = await dbContext.AuditLogs.FirstOrDefaultAsync(a => a.EntityId == userId.ToString() && a.Action == AuditAction.RoleAssign);
        Assert.NotNull(audit);
        Assert.Equal(adminId.ToString(), audit.UserId);
    }

    [Fact]
    public async Task CreateUserAsync_DuplicateEmail_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        await SeedSystemRolesAsync(dbContext);
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        dbContext.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = "existing@nexus.local",
            PasswordHash = "hash",
            FirstName = "Existing",
            LastName = "User",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var dto = new CreateAdminUserDto
        {
            Email = "existing@nexus.local",
            Password = "Password123!",
            FirstName = "New",
            LastName = "User"
        };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.CreateUserAsync(dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("EMAIL_ALREADY_EXISTS", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateUserAsync_PasswordTooShort_ThrowsValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new CreateAdminUserDto
        {
            Email = "valid@nexus.local",
            Password = "123", // Short password (< 8 chars)
            FirstName = "Van",
            LastName = "Nguyen"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dto, null, CancellationToken.None));

        Assert.Equal("VAL_INVALID_PASSWORD", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateUserAsync_MissingEmail_ThrowsValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new CreateAdminUserDto
        {
            Email = "",
            Password = "Password123!",
            FirstName = "Van",
            LastName = "Nguyen"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dto, null, CancellationToken.None));

        Assert.Equal("VAL_INVALID_EMAIL", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateUserAsync_MissingFirstOrLastName_ThrowsValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dtoNoFirst = new CreateAdminUserDto
        {
            Email = "test@nexus.local",
            Password = "Password123!",
            FirstName = "",
            LastName = "Nguyen"
        };

        var ex1 = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dtoNoFirst, null, CancellationToken.None));
        Assert.Equal("VAL_INVALID_FIRST_NAME", ex1.ErrorCode);

        var dtoNoLast = new CreateAdminUserDto
        {
            Email = "test@nexus.local",
            Password = "Password123!",
            FirstName = "Van",
            LastName = ""
        };

        var ex2 = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dtoNoLast, null, CancellationToken.None));
        Assert.Equal("VAL_INVALID_LAST_NAME", ex2.ErrorCode);
    }

    [Fact]
    public async Task CreateUserAsync_WhenBothAdminAndStaffRequested_ThrowsSodViolationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        await SeedSystemRolesAsync(dbContext);
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new CreateAdminUserDto
        {
            Email = "dual.role@nexus.local",
            Password = "Password123!",
            FirstName = "Super",
            LastName = "Staff",
            RoleCodes = new List<string> { "staff", "admin" }
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("SOD_VIOLATION", ex.ErrorCode);
    }

    [Fact]
    public async Task CreateUserAsync_WhenSellerRoleRequested_ThrowsCannotCreateSellerException()
    {
        using var dbContext = CreateInMemoryDbContext();
        await SeedSystemRolesAsync(dbContext);
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new CreateAdminUserDto
        {
            Email = "seller.attempt@nexus.local",
            Password = "Password123!",
            FirstName = "Shop",
            LastName = "Owner",
            RoleCodes = new List<string> { "seller" }
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.CreateUserAsync(dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("CANNOT_CREATE_SELLER", ex.ErrorCode);
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("Seller accounts cannot be created directly by administrator", ex.Message);
    }

    [Fact]
    public async Task GetUsersAsync_Pagination_CalculatesCorrectOffsetsAndTotals()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        for (int i = 1; i <= 5; i++)
        {
            dbContext.Users.Add(new User
            {
                Id = Guid.NewGuid(),
                Email = $"user{i}@nexus.local",
                PasswordHash = "hash",
                FirstName = $"User{i}",
                LastName = "Test",
                Status = UserStatus.Active,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(i)
            });
        }
        await dbContext.SaveChangesAsync();

        // Page 1, Limit 2
        var page1 = await service.GetUsersAsync(page: 1, limit: 2, cancellationToken: CancellationToken.None);
        Assert.Equal(5, page1.Pagination.TotalCount);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(1, page1.Pagination.PageIndex);
        Assert.Equal(2, page1.Pagination.PageSize);
        Assert.Equal("user5@nexus.local", page1.Items[0].Email); // Newest first

        // Page 3, Limit 2 (last page with 1 item remaining)
        var page3 = await service.GetUsersAsync(page: 3, limit: 2, cancellationToken: CancellationToken.None);
        Assert.Equal(5, page3.Pagination.TotalCount);
        Assert.Single(page3.Items);
        Assert.Equal(3, page3.Pagination.PageIndex);
    }

    [Fact]
    public async Task GetUsersAsync_KeywordSearch_MatchesEmailOrNameOrPhone()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        dbContext.Users.AddRange(
            new User
            {
                Id = Guid.NewGuid(),
                Email = "alex.rivers@nexus.local",
                PasswordHash = "hash",
                FirstName = "Alex",
                LastName = "Rivers",
                PhoneNumber = "+84901234567",
                Status = UserStatus.Active
            },
            new User
            {
                Id = Guid.NewGuid(),
                Email = "john.doe@nexus.local",
                PasswordHash = "hash",
                FirstName = "John",
                LastName = "Doe",
                PhoneNumber = "+84909876543",
                Status = UserStatus.Active
            }
        );
        await dbContext.SaveChangesAsync();

        // Search by keyword "alex"
        var searchAlex = await service.GetUsersAsync(keyword: "alex", cancellationToken: CancellationToken.None);
        Assert.Equal(1, searchAlex.Pagination.TotalCount);
        Assert.Single(searchAlex.Items);
        Assert.Equal("alex.rivers@nexus.local", searchAlex.Items[0].Email);

        // Search by phone "9876543"
        var searchPhone = await service.GetUsersAsync(keyword: "9876543", cancellationToken: CancellationToken.None);
        Assert.Equal(1, searchPhone.Pagination.TotalCount);
        Assert.Equal("john.doe@nexus.local", searchPhone.Items[0].Email);
    }

    [Fact]
    public async Task GetUsersAsync_UserIdFilterAndUuidKeyword_ReturnsOnlyMatchingUser()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var targetId = Guid.Parse("151a5e7c-ee2d-4daa-8538-b6f3b94618c0");
        var otherId = Guid.Parse("54786612-7dc7-4143-b641-fb34532b33b3");

        dbContext.Users.AddRange(
            new User
            {
                Id = targetId,
                Email = "target.user@nexus.local",
                PasswordHash = "hash",
                FirstName = "Target",
                LastName = "User",
                Status = UserStatus.Active
            },
            new User
            {
                Id = otherId,
                Email = "other.user@nexus.local",
                PasswordHash = "hash",
                FirstName = "Other",
                LastName = "User",
                Status = UserStatus.Active
            }
        );
        await dbContext.SaveChangesAsync();

        var byUserId = await service.GetUsersAsync(userId: targetId, cancellationToken: CancellationToken.None);
        Assert.Equal(1, byUserId.Pagination.TotalCount);
        Assert.Single(byUserId.Items);
        Assert.Equal(targetId.ToString(), byUserId.Items[0].Id);

        var byUuidKeyword = await service.GetUsersAsync(keyword: targetId.ToString(), cancellationToken: CancellationToken.None);
        Assert.Equal(1, byUuidKeyword.Pagination.TotalCount);
        Assert.Single(byUuidKeyword.Items);
        Assert.Equal(targetId.ToString(), byUuidKeyword.Items[0].Id);

        var byMissingUserId = await service.GetUsersAsync(userId: Guid.NewGuid(), cancellationToken: CancellationToken.None);
        Assert.Equal(0, byMissingUserId.Pagination.TotalCount);
        Assert.Empty(byMissingUserId.Items);
    }

    [Fact]
    public async Task GetUsersAsync_RoleFilter_ReturnsOnlyMatchingRoleUsers()
    {
        using var dbContext = CreateInMemoryDbContext();
        await SeedSystemRolesAsync(dbContext);
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var staffRole = await dbContext.Roles.FirstAsync(r => r.RoleCode == RoleType.SupportStaff);
        var buyerRole = await dbContext.Roles.FirstAsync(r => r.RoleCode == RoleType.Buyer);

        var staffUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "staff.role@nexus.local",
            PasswordHash = "hash",
            FirstName = "Staff",
            LastName = "Person",
            Status = UserStatus.Active
        };
        var buyerUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "buyer.role@nexus.local",
            PasswordHash = "hash",
            FirstName = "Buyer",
            LastName = "Person",
            Status = UserStatus.Active
        };

        dbContext.Users.AddRange(staffUser, buyerUser);
        staffUser.RoleId = staffRole.Id;
        staffUser.Role = staffRole;
        buyerUser.RoleId = buyerRole.Id;
        buyerUser.Role = buyerRole;
        await dbContext.SaveChangesAsync();

        var staffList = await service.GetUsersAsync(role: "staff", cancellationToken: CancellationToken.None);
        Assert.Equal(1, staffList.Pagination.TotalCount);
        Assert.Single(staffList.Items);
        Assert.Equal("staff.role@nexus.local", staffList.Items[0].Email);
    }

    [Fact]
    public async Task GetUsersAsync_StatusFilter_ReturnsOnlyMatchingStatusUsers()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        dbContext.Users.AddRange(
            new User
            {
                Id = Guid.NewGuid(),
                Email = "active@nexus.local",
                PasswordHash = "hash",
                FirstName = "Active",
                LastName = "User",
                Status = UserStatus.Active
            },
            new User
            {
                Id = Guid.NewGuid(),
                Email = "banned@nexus.local",
                PasswordHash = "hash",
                FirstName = "Banned",
                LastName = "User",
                Status = UserStatus.Banned
            }
        );
        await dbContext.SaveChangesAsync();

        var bannedResult = await service.GetUsersAsync(status: "banned", cancellationToken: CancellationToken.None);
        Assert.Equal(1, bannedResult.Pagination.TotalCount);
        Assert.Single(bannedResult.Items);
        Assert.Equal("banned@nexus.local", bannedResult.Items[0].Email);
    }

    [Fact]
    public async Task GetUserDetailAsync_WhenUserExists_ReturnsCompleteDetailWithRolesPermissionsReputation()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var perm1 = new Permission { Id = Guid.NewGuid(), PermissionCode = "USER.VIEW", PermissionName = "View User", Category = "USER" };
        var perm2 = new Permission { Id = Guid.NewGuid(), PermissionCode = "ORDER.CREATE", PermissionName = "Create Order", Category = "ORDER" };
        dbContext.Permissions.AddRange(perm1, perm2);

        var role = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" };
        dbContext.Roles.Add(role);

        var rp1 = new RolePermission { Id = Guid.NewGuid(), RoleId = role.Id, PermissionId = perm1.Id };
        var rp2 = new RolePermission { Id = Guid.NewGuid(), RoleId = role.Id, PermissionId = perm2.Id };
        dbContext.RolePermissions.AddRange(rp1, rp2);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "staff.detail@nexus.local",
            PasswordHash = "hash",
            FirstName = "Thanh",
            LastName = "Vinh",
            Username = "vinhth",
            PhoneNumber = "+84912345678",
            IdentifyNumber = "079200000001",
            AvatarUrl = "https://cdn.nexus.local/avatars/vinhth.png",
            Gender = Gender.Male,
            DateOfBirth = new DateTimeOffset(2000, 1, 15, 0, 0, 0, TimeSpan.Zero),
            Address = "District 1, Ho Chi Minh City",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);

        user.RoleId = role.Id;
        user.Role = role;

        var repScore = new ReputationScore
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CurrentScore = 80,
            TrustLevel = TrustLevel.Good,
            SellerScore = 75,
            SellerTrustLevel = TrustLevel.Good
        };
        dbContext.ReputationScores.Add(repScore);

        var repLog = new ReputationLog
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TargetRole = TargetRole.Seller,
            ChangeAmount = 5,
            ScoreAfter = 75,
            Reason = ReputationChangeReason.OrderCompleted,
            Note = "Delivered on time",
            CreatedAt = DateTimeOffset.UtcNow
        };
        dbContext.ReputationLogs.Add(repLog);

        await dbContext.SaveChangesAsync();

        var detail = await service.GetUserDetailAsync(userId, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.Equal(userId.ToString(), detail.Id);
        Assert.Equal("staff.detail@nexus.local", detail.Email);
        Assert.Equal("vinhth", detail.Username);
        Assert.Equal("Thanh Vinh", detail.DisplayName);
        Assert.Equal("+84912345678", detail.PhoneNumber);
        Assert.Equal("079200000001", detail.IdentifyNumber);
        Assert.Equal("Male", detail.Gender);
        Assert.Equal(80, detail.ReputationScore);
        Assert.Equal("Good", detail.TrustLevel);
        Assert.Equal(75, detail.SellerReputationScore);
        Assert.Equal("Good", detail.SellerTrustLevel);
        Assert.Contains("support staff", detail.Roles);
        Assert.Contains("user.view", detail.Permissions);
        Assert.Contains("order.create", detail.Permissions);
        Assert.Single(detail.ReputationLogs);
        Assert.Equal("Seller", detail.ReputationLogs[0].TargetRole);
        Assert.Equal(5, detail.ReputationLogs[0].ChangeAmount);
        Assert.Equal(75, detail.ReputationLogs[0].ScoreAfter);
        Assert.Equal("Delivered on time", detail.ReputationLogs[0].Note);
    }

    [Fact]
    public async Task GetUserDetailAsync_WhenUserIsSeller_ReturnsSellerProfile()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "seller.tech@nexus.local",
            PasswordHash = "hash",
            FirstName = "Shop",
            LastName = "Tech",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        var sellerProfile = new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ShopName = "Nexus Official Tech Store",
            Hotline = "19001234",
            BusinessEmail = "techstore@nexus.local",
            PickupAddress = "123 Le Loi, D1, HCMC",
            ProvinceId = 1,
            DistrictId = 2,
            WardCode = "10001",
            Status = SellerProfileStatus.Approved,
            ReviewedAt = DateTimeOffset.UtcNow
        };
        dbContext.SellerProfiles.Add(sellerProfile);

        await dbContext.SaveChangesAsync();

        var detail = await service.GetUserDetailAsync(userId, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.True(detail.IsSeller);
        Assert.NotNull(detail.SellerProfile);
        Assert.Equal("Nexus Official Tech Store", detail.SellerProfile.ShopName);
        Assert.Equal("Approved", detail.SellerProfile.Status);
        Assert.Equal("19001234", detail.SellerProfile.Hotline);
    }

    [Fact]
    public async Task GetUserDetailAsync_WhenUserIsNotSeller_ReturnsNullSellerProfile()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "buyer.only@nexus.local",
            PasswordHash = "hash",
            FirstName = "Regular",
            LastName = "Buyer",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var detail = await service.GetUserDetailAsync(userId, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.False(detail.IsSeller);
        Assert.Null(detail.SellerProfile);
    }

    [Fact]
    public async Task GetUserDetailAsync_WhenUserNotFound_ThrowsDomainExceptionWithUserNotFoundCode()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var nonExistentUserId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.GetUserDetailAsync(nonExistentUserId, CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
        Assert.Equal("User account not found.", ex.Message);
    }

    [Fact]
    public async Task GetRolesAsync_ReturnsAllActiveRolesWithPermissionsCount()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var r1 = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer", IsSystemRole = true, IsActive = true };
        var r2 = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Admin, RoleName = "Administrator", IsSystemRole = true, IsActive = true };
        dbContext.Roles.AddRange(r1, r2);

        var perm = new Permission { Id = Guid.NewGuid(), PermissionCode = "ROLE.VIEW", PermissionName = "View Roles", Category = "ROLE" };
        dbContext.Permissions.Add(perm);
        dbContext.RolePermissions.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = r2.Id, PermissionId = perm.Id });

        await dbContext.SaveChangesAsync();

        var result = await service.GetRolesAsync(CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(2, result.Roles.Count);
        var adminRole = result.Roles.FirstOrDefault(r => r.RoleCode == "Admin");
        Assert.NotNull(adminRole);
        Assert.Equal("Administrator", adminRole.RoleName);
        Assert.Equal(1, adminRole.PermissionsCount);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenValidPayload_UpdatesUserRolesAndLogsAudit()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rStaff = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" };
        dbContext.Roles.AddRange(rBuyer, rStaff);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "promote.staff@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rBuyer.Id;
        user.Role = rBuyer;
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "staff" },
            Reason = "Promoted to support staff"
        };
        var adminId = Guid.NewGuid();

        var result = await service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(targetUserId.ToString(), result.UserId);
        Assert.Contains("supportstaff", result.Roles);

        var auditLog = await dbContext.AuditLogs.FirstOrDefaultAsync(a => a.EntityId == targetUserId.ToString());
        Assert.NotNull(auditLog);
        Assert.Equal(AuditAction.RoleAssign, auditLog.Action);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenAttemptingToAssignSellerDirectly_ThrowsCannotAssignSellerRoleDirectlyException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rSeller = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" };
        dbContext.Roles.AddRange(rBuyer, rSeller);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "seller.direct@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rBuyer.Id;
        user.Role = rBuyer;
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "seller" },
            Reason = "Attempt direct seller assignment"
        };
        var adminId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None));

        Assert.Equal("CANNOT_ASSIGN_SELLER_ROLE_DIRECTLY", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenAttemptingToRevokeSellerDirectly_ThrowsCannotRevokeSellerRoleDirectlyException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rSeller = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" };
        dbContext.Roles.AddRange(rBuyer, rSeller);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "seller.revoke@nexus.local",
            PasswordHash = "hash",
            FirstName = "Seller",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rSeller.Id;
        user.Role = rSeller;
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "buyer" },
            Reason = "Attempt direct seller role revocation"
        };
        var adminId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None));

        Assert.Equal("CANNOT_REVOKE_SELLER_ROLE_DIRECTLY", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenSellerShopIsAlreadySuspended_AllowsRevokingSellerRoleWithoutDeadlock()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rSeller = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" };
        dbContext.Roles.AddRange(rBuyer, rSeller);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "suspended.seller@nexus.local",
            PasswordHash = "hash",
            FirstName = "Suspended",
            LastName = "Seller",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rSeller.Id;
        user.Role = rSeller;

        var sellerProfile = new SellerProfile
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            ShopName = "Suspended Shop",
            PickupAddress = "Address 1",
            ProvinceId = 1,
            DistrictId = 1,
            WardCode = "W1",
            Hotline = "0911111111",
            Status = SellerProfileStatus.Suspended
        };
        dbContext.SellerProfiles.Add(sellerProfile);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "buyer" },
            Reason = "User shop is suspended, admin revokes seller role"
        };
        var adminId = Guid.NewGuid();

        // When shop is already suspended, admin SHOULD be able to revoke seller role without deadlock
        var result = await service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.DoesNotContain("seller", result.Roles);
        Assert.Contains("buyer", result.Roles);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenRoleCodeIsWhitespace_ThrowsInvalidRoleException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        dbContext.Roles.Add(rBuyer);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "whitespace.role@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "   " },
            Reason = "Whitespace role test"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(targetUserId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_ROLE", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenPassingGuidRoleIds_ResolvesRolesCorrectly()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rStaff = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" };
        dbContext.Roles.AddRange(rBuyer, rStaff);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "guid.roles@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rBuyer.Id; user.Role = rBuyer;
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleIds = new List<string> { rStaff.Id.ToString() },
            Reason = "Assign SupportStaff via GUID RoleId"
        };
        var adminId = Guid.NewGuid();

        var result = await service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains("supportstaff", result.Roles);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenInvalidRoleCodePassed_ThrowsInvalidRoleException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        dbContext.Roles.Add(rBuyer);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "invalid.role@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "super_manager_xyz" },
            Reason = "Assign bogus role"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(targetUserId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_ROLE", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenRolesUpdated_RevokesActiveRefreshTokens()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rStaff = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" };
        dbContext.Roles.AddRange(rBuyer, rStaff);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "token.revoke@nexus.local",
            PasswordHash = "hash",
            FirstName = "Target",
            LastName = "User",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        user.RoleId = rBuyer.Id; user.Role = rBuyer;

        var token1 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            TokenHash = "token_hash_1",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var token2 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = targetUserId,
            TokenHash = "token_hash_2",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.RefreshTokens.AddRange(token1, token2);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "staff" },
            Reason = "Promote to staff, revoke existing tokens"
        };

        await service.AssignUserRolesAsync(targetUserId, dto, Guid.NewGuid(), CancellationToken.None);

        var refreshedTokens = await dbContext.RefreshTokens.Where(t => t.UserId == targetUserId).ToListAsync();
        Assert.All(refreshedTokens, t => Assert.True(t.IsRevoked));
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenUpdatingRole_UpdatesUsersRoleIdDirectly()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        var rStaff = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.SupportStaff, RoleName = "Support Staff" };
        dbContext.Roles.AddRange(rBuyer, rStaff);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "reactivate.staff@nexus.local",
            PasswordHash = "hash",
            FirstName = "Reactivate",
            LastName = "User",
            Status = UserStatus.Active,
            RoleId = rBuyer.Id,
            Role = rBuyer
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "staff" },
            Reason = "Re-granting staff role"
        };
        var adminId = Guid.NewGuid();

        var result = await service.AssignUserRolesAsync(targetUserId, dto, adminId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Single(result.Roles);
        Assert.Contains("supportstaff", result.Roles);

        var updatedUser = await dbContext.Users.FindAsync(targetUserId);
        Assert.NotNull(updatedUser);
        Assert.Equal(rStaff.Id, updatedUser.RoleId);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenBothAdminAndStaffRequested_ThrowsSodViolationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var targetUserId = Guid.NewGuid();
        var user = new User
        {
            Id = targetUserId,
            Email = "sod.target@nexus.local",
            PasswordHash = "hash",
            FirstName = "Sod",
            LastName = "Violator",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "admin", "staff" },
            Reason = "Attempt illegal dual privilege"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(targetUserId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("SOD_VIOLATION", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenAttemptingToDemoteLastAdmin_ThrowsCannotDemoteLastAdminException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rAdmin = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Admin, RoleName = "Administrator" };
        var rBuyer = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Buyer, RoleName = "Buyer" };
        dbContext.Roles.AddRange(rAdmin, rBuyer);

        var soleAdminId = Guid.NewGuid();
        var soleAdmin = new User
        {
            Id = soleAdminId,
            Email = "sole.admin@nexus.local",
            PasswordHash = "hash",
            FirstName = "Sole",
            LastName = "Admin",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(soleAdmin);
        soleAdmin.RoleId = rAdmin.Id; soleAdmin.Role = rAdmin;
        await dbContext.SaveChangesAsync();

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "buyer" },
            Reason = "Demoting sole admin"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.AssignUserRolesAsync(soleAdminId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("CANNOT_DEMOTE_LAST_ADMIN", ex.ErrorCode);
    }

    [Fact]
    public async Task AssignUserRolesAsync_WhenTargetUserNotFound_ThrowsUserNotFoundException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new AssignAdminUserRolesDto
        {
            RoleCodes = new List<string> { "buyer" },
            Reason = "Assign to nonexistent"
        };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.AssignUserRolesAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenValidPayload_UpdatesUserAndRecordsAuditLog()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var existingUser = new User
        {
            Id = userId,
            Email = "user.to.update@nexus.local",
            PasswordHash = "hash",
            FirstName = "OldFirst",
            LastName = "OldLast",
            PhoneNumber = "0900000000",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(existingUser);
        await dbContext.SaveChangesAsync();

        var dto = new UpdateAdminUserDto
        {
            FirstName = "NewFirst",
            LastName = "NewLast",
            PhoneNumber = "0911111111",
            Status = "BANNED",
            Reason = "Violation of platform terms"
        };

        var response = await service.UpdateUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal(userId.ToString(), response.Id);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("NewFirst", response.FirstName);
        Assert.Equal("NewLast", response.LastName);
        Assert.Equal("0911111111", response.PhoneNumber);
        Assert.Equal("Banned", response.Status);
        Assert.Equal(adminId.ToString(), response.UpdatedBy);
        Assert.Equal("User updated successfully.", response.Message);

        // Verify DB User
        var updatedDbUser = await dbContext.Users.FirstAsync(u => u.Id == userId);
        Assert.Equal("NewFirst", updatedDbUser.FirstName);
        Assert.Equal("NewLast", updatedDbUser.LastName);
        Assert.Equal("0911111111", updatedDbUser.PhoneNumber);
        Assert.Equal(UserStatus.Banned, updatedDbUser.Status);
        Assert.NotNull(updatedDbUser.BannedAt);
        Assert.Equal(adminId, updatedDbUser.BannedBy);
        Assert.Equal("Violation of platform terms", updatedDbUser.BanReason);
        Assert.Equal(adminId, updatedDbUser.UpdatedBy);

        // Verify DB AuditLog
        var auditLogs = await dbContext.AuditLogs.Where(a => a.EntityId == userId.ToString()).ToListAsync();
        Assert.Single(auditLogs);
        var audit = auditLogs[0];
        Assert.Equal("user-service", audit.ServiceName);
        Assert.Equal(AuditAction.UserUpdate, audit.Action);
        Assert.Equal("User", audit.EntityName);
        Assert.Equal(adminId.ToString(), audit.UserId);
        Assert.Contains("OldFirst", audit.OldValues);
        Assert.Contains("NewFirst", audit.NewValues);
        Assert.Contains("Violation of platform terms", audit.NewValues);
        Assert.Contains("FirstName", audit.ChangedColumns);
        Assert.Contains("LastName", audit.ChangedColumns);
        Assert.Contains("PhoneNumber", audit.ChangedColumns);
        Assert.Contains("Status", audit.ChangedColumns);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenStatusUnbanned_ClearsBanFields()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var existingUser = new User
        {
            Id = userId,
            Email = "banned.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Banned",
            LastName = "User",
            PhoneNumber = "0988888888",
            Status = UserStatus.Banned,
            BannedAt = DateTimeOffset.UtcNow.AddDays(-5),
            BannedBy = Guid.NewGuid(),
            BanReason = "Previous penalty"
        };
        dbContext.Users.Add(existingUser);
        await dbContext.SaveChangesAsync();

        var dto = new UpdateAdminUserDto
        {
            Status = "ACTIVE",
            Reason = "Admin approved user appeal after review"
        };

        var response = await service.UpdateUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.Equal("Active", response.Status);

        var updatedDbUser = await dbContext.Users.FirstAsync(u => u.Id == userId);
        Assert.Equal(UserStatus.Active, updatedDbUser.Status);
        Assert.Null(updatedDbUser.BannedAt);
        Assert.Null(updatedDbUser.BannedBy);
        Assert.Null(updatedDbUser.BanReason);

        var audit = await dbContext.AuditLogs.FirstAsync(a => a.EntityId == userId.ToString());
        Assert.Equal(AuditAction.UserUpdate, audit.Action);
        Assert.Contains("BannedAt", audit.ChangedColumns);
        Assert.Contains("Admin approved user appeal", audit.NewValues);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenReasonIsMissing_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var dto = new UpdateAdminUserDto
        {
            FirstName = "NewFirst",
            Reason = "   "
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.UpdateUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenUserNotFound_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new UpdateAdminUserDto
        {
            FirstName = "NewFirst",
            Reason = "Valid reason"
        };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.UpdateUserAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenStatusIsInvalid_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "test.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Test",
            LastName = "User",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var dto = new UpdateAdminUserDto
        {
            Status = "SUPER_ACTIVE",
            Reason = "Invalid status test"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.UpdateUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_USER_STATUS", ex.ErrorCode);
    }

    [Fact]
    public async Task UpdateUserAsync_WhenFirstOrLastNameEmpty_ThrowsValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "test.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Test",
            LastName = "User",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var dto1 = new UpdateAdminUserDto
        {
            FirstName = "   ",
            Reason = "Valid reason"
        };

        var ex1 = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.UpdateUserAsync(userId, dto1, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("VAL_INVALID_FIRST_NAME", ex1.ErrorCode);

        var dto2 = new UpdateAdminUserDto
        {
            LastName = "   ",
            Reason = "Valid reason"
        };

        var ex2 = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.UpdateUserAsync(userId, dto2, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("VAL_INVALID_LAST_NAME", ex2.ErrorCode);
    }

    [Fact]
    public async Task DeleteUserAsync_WhenValidInput_SoftDeletesUserRevokesTokensAndRecordsAuditLog()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "todelete.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Delete",
            LastName = "Target",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(user);

        // Add 2 active refresh tokens
        var token1 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash1",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false
        };
        var token2 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash2",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false
        };
        dbContext.RefreshTokens.AddRange(token1, token2);
        await dbContext.SaveChangesAsync();

        var dto = new DeleteAdminUserDto
        {
            Reason = "Severe breach of trust and fraudulent activity"
        };

        await service.DeleteUserAsync(userId, dto, adminId, CancellationToken.None);

        // Verify DB User
        var deletedDbUser = await dbContext.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        Assert.True(deletedDbUser.IsDeleted);
        Assert.NotNull(deletedDbUser.DeletedAt);
        Assert.Equal(UserStatus.Deleted, deletedDbUser.Status);
        Assert.Equal(adminId, deletedDbUser.UpdatedBy);

        // Verify RefreshTokens
        var tokens = await dbContext.RefreshTokens.Where(t => t.UserId == userId).ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t =>
        {
            Assert.True(t.IsRevoked);
            Assert.NotNull(t.RevokedAt);
        });

        // Verify AuditLog
        var audit = await dbContext.AuditLogs.FirstAsync(a => a.EntityId == userId.ToString());
        Assert.Equal(AuditAction.SoftDelete, audit.Action);
        Assert.Equal("User", audit.EntityName);
        Assert.Equal(adminId.ToString(), audit.UserId);
        Assert.Contains("Severe breach of trust", audit.NewValues);
        Assert.Contains("\"RevokedTokensCount\":2", audit.NewValues);
        Assert.Contains("IsDeleted", audit.ChangedColumns);
        Assert.Contains("DeletedAt", audit.ChangedColumns);
        Assert.Contains("Status", audit.ChangedColumns);
    }

    [Fact]
    public async Task DeleteUserAsync_WhenAttemptingToDeleteLastAdmin_ThrowsCannotDeleteLastAdminException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rAdmin = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Admin, RoleName = "Administrator" };
        dbContext.Roles.Add(rAdmin);

        var soleAdminId = Guid.NewGuid();
        var soleAdmin = new User
        {
            Id = soleAdminId,
            Email = "sole.admin.del@nexus.local",
            PasswordHash = "hash",
            FirstName = "Sole",
            LastName = "Admin",
            Status = UserStatus.Active
        };
        dbContext.Users.Add(soleAdmin);
        soleAdmin.RoleId = rAdmin.Id; soleAdmin.Role = rAdmin;
        await dbContext.SaveChangesAsync();

        var dto = new DeleteAdminUserDto
        {
            Reason = "Attempt deleting the last admin"
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.DeleteUserAsync(soleAdminId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("CANNOT_DELETE_LAST_ADMIN", ex.ErrorCode);
    }

    [Fact]
    public async Task DeleteUserAsync_WhenUserNotFound_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new DeleteAdminUserDto
        {
            Reason = "Delete missing user"
        };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.DeleteUserAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task DeleteUserAsync_WhenUserAlreadyDeleted_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "already.deleted@nexus.local",
            PasswordHash = "hash",
            FirstName = "Already",
            LastName = "Deleted",
            Status = UserStatus.Deleted,
            IsDeleted = true,
            DeletedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new DeleteAdminUserDto
        {
            Reason = "Delete again"
        };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.DeleteUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_ALREADY_DELETED", ex.ErrorCode);
    }

    [Fact]
    public async Task DeleteUserAsync_WhenReasonIsMissing_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var dto = new DeleteAdminUserDto
        {
            Reason = "   "
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.DeleteUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    // ---------------------------------------------------------
    // ADMIN-05: BanUserAsync Tests
    // ---------------------------------------------------------

    [Fact]
    public async Task BanUserAsync_ValidRequest_BansUserAndRevokesTokens()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        var user = new User
        {
            Id = userId,
            Email = "violator@nexus.local",
            PasswordHash = "hash",
            FirstName = "Bad",
            LastName = "Actor",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);

        dbContext.RefreshTokens.AddRange(
            new RefreshToken { Id = Guid.NewGuid(), UserId = userId, TokenHash = "token1", ExpiresAt = DateTimeOffset.UtcNow.AddDays(7), IsRevoked = false },
            new RefreshToken { Id = Guid.NewGuid(), UserId = userId, TokenHash = "token2", ExpiresAt = DateTimeOffset.UtcNow.AddDays(7), IsRevoked = false }
        );
        await dbContext.SaveChangesAsync();

        var dto = new BanAdminUserDto
        {
            Reason = "Multiple fraudulent bids placed on auction #4582."
        };

        var response = await service.BanUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("Banned", response.Status);
        Assert.Equal(dto.Reason, response.BanReason);
        Assert.Equal(adminId.ToString(), response.BannedBy);
        Assert.Equal(2, response.RevokedTokensCount);

        // Verify DB state
        var dbUser = await dbContext.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        Assert.Equal(UserStatus.Banned, dbUser.Status);
        Assert.NotNull(dbUser.BannedAt);
        Assert.Equal(adminId, dbUser.BannedBy);
        Assert.Equal(dto.Reason, dbUser.BanReason);

        var dbTokens = await dbContext.RefreshTokens.Where(t => t.UserId == userId).ToListAsync();
        Assert.All(dbTokens, t => Assert.True(t.IsRevoked));

        var auditLog = await dbContext.AuditLogs.FirstAsync(a => a.EntityId == userId.ToString() && a.Action == AuditAction.UserBan);
        Assert.NotNull(auditLog);
        Assert.Equal(adminId.ToString(), auditLog.UserId);
    }

    [Fact]
    public async Task BanUserAsync_WhenSelfBan_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var adminId = Guid.NewGuid();
        var dto = new BanAdminUserDto { Reason = "Attempt to ban self" };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.BanUserAsync(adminId, dto, adminId, CancellationToken.None));

        Assert.Equal("CANNOT_BAN_SELF", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenLastAdmin_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var rAdmin = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Admin, RoleName = "Administrator" };
        dbContext.Roles.Add(rAdmin);

        var adminId = Guid.NewGuid();
        var callerAdminId = Guid.NewGuid();

        var adminUser = new User
        {
            Id = adminId,
            Email = "sole.admin@nexus.local",
            PasswordHash = "hash",
            FirstName = "Sole",
            LastName = "Admin",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(adminUser);

        adminUser.RoleId = rAdmin.Id;
        adminUser.Role = rAdmin;
        await dbContext.SaveChangesAsync();

        var dto = new BanAdminUserDto { Reason = "Banning the last admin" };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.BanUserAsync(adminId, dto, callerAdminId, CancellationToken.None));

        Assert.Equal("CANNOT_BAN_LAST_ADMIN", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenAlreadyBanned_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "already.banned@nexus.local",
            PasswordHash = "hash",
            FirstName = "Already",
            LastName = "Banned",
            Status = UserStatus.Banned,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var dto = new BanAdminUserDto { Reason = "Ban again" };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.BanUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_ALREADY_BANNED", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenUserNotFound_ThrowsDomainException_404()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new BanAdminUserDto { Reason = "Non existent" };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.BanUserAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenUserAlreadyDeleted_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "deleted.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Deleted",
            LastName = "User",
            Status = UserStatus.Deleted,
            IsDeleted = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var dto = new BanAdminUserDto { Reason = "Ban deleted" };

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.BanUserAsync(userId, dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_ALREADY_DELETED", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenReasonIsMissing_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new BanAdminUserDto { Reason = "   " };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.BanUserAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    [Fact]
    public async Task BanUserAsync_WhenReasonExceeds1000Chars_ThrowsBusinessRuleValidationException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var dto = new BanAdminUserDto { Reason = new string('A', 1001) };

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            service.BanUserAsync(Guid.NewGuid(), dto, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    // ---------------------------------------------------------
    // ADMIN-06: UnbanUserAsync Tests
    // ---------------------------------------------------------

    [Fact]
    public async Task UnbanUserAsync_WhenUserIsBannedAndVerified_RestoresActiveStatus()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        var user = new User
        {
            Id = userId,
            Email = "reformed@nexus.local",
            PasswordHash = "hash",
            FirstName = "Reformed",
            LastName = "User",
            Status = UserStatus.Banned,
            EmailVerifiedAt = DateTimeOffset.UtcNow.AddDays(-10),
            BannedAt = DateTimeOffset.UtcNow.AddDays(-2),
            BannedBy = adminId,
            BanReason = "Previous violation",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new UnbanAdminUserDto { Reason = "Appeal granted after investigation." };

        var response = await service.UnbanUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal(userId.ToString(), response.UserId);
        Assert.Equal("Active", response.Status);
        Assert.Equal(adminId.ToString(), response.UnbannedBy);

        var dbUser = await dbContext.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        Assert.Equal(UserStatus.Active, dbUser.Status);
        Assert.Null(dbUser.BannedAt);
        Assert.Null(dbUser.BannedBy);
        Assert.Null(dbUser.BanReason);

        var auditLog = await dbContext.AuditLogs.FirstAsync(a => a.EntityId == userId.ToString() && a.Action == AuditAction.UserUnban);
        Assert.NotNull(auditLog);
    }

    [Fact]
    public async Task UnbanUserAsync_WhenUserIsBannedAndNotVerified_RestoresPendingVerificationStatus()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "unverified.banned@nexus.local",
            PasswordHash = "hash",
            FirstName = "Unverified",
            LastName = "User",
            Status = UserStatus.Banned,
            EmailVerifiedAt = null,
            BannedAt = DateTimeOffset.UtcNow.AddDays(-1),
            BanReason = "Suspicious unverified activity",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var response = await service.UnbanUserAsync(userId, null, Guid.NewGuid(), CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("PendingVerification", response.Status);

        var dbUser = await dbContext.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        Assert.Equal(UserStatus.PendingVerification, dbUser.Status);
    }

    [Fact]
    public async Task UnbanUserAsync_WhenUserNotBanned_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "active.user@nexus.local",
            PasswordHash = "hash",
            FirstName = "Active",
            LastName = "User",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.UnbanUserAsync(userId, null, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_BANNED", ex.ErrorCode);
    }

    [Fact]
    public async Task UnbanUserAsync_WhenUserNotFound_ThrowsDomainException_404()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.UnbanUserAsync(Guid.NewGuid(), null, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task UnbanUserAsync_WhenUserAlreadyDeleted_ThrowsDomainException()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "deleted.user2@nexus.local",
            PasswordHash = "hash",
            FirstName = "Deleted",
            LastName = "User",
            Status = UserStatus.Deleted,
            IsDeleted = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.UnbanUserAsync(userId, null, Guid.NewGuid(), CancellationToken.None));

        Assert.Equal("USER_ALREADY_DELETED", ex.ErrorCode);
    }

    private sealed class AdminFakeEmailNotificationClient : global::User.Application.Interfaces.IEmailNotificationClient
    {
        public List<(string Email, string FullName, string Reason)> BannedEmails { get; } = new();
        public List<(string Email, string FullName, string? Reason)> UnbannedEmails { get; } = new();

        public Task<bool> SendOtpEmailAsync(
            string email,
            string fullName,
            string otpCode,
            int expiresInMinutes = 5,
            string? purpose = null,
            string? traceId = null,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> SendSellerDecisionEmailAsync(
            string sourceEventId,
            Guid registrationId,
            Guid userId,
            string email,
            string fullName,
            string shopName,
            bool isApproved,
            string? reason,
            DateTimeOffset decidedAt,
            string? traceId = null,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> SendAccountStatusChangedEmailAsync(
            string sourceEventId,
            Guid userId,
            string email,
            string fullName,
            bool isBanned,
            string? reason,
            DateTimeOffset changedAt,
            string? traceId = null,
            CancellationToken cancellationToken = default)
        {
            if (isBanned)
            {
                BannedEmails.Add((email, fullName, reason ?? string.Empty));
            }
            else
            {
                UnbannedEmails.Add((email, fullName, reason));
            }
            return Task.FromResult(true);
        }

        public Task<bool> SendPasswordChangedEmailAsync(
            string sourceEventId,
            Guid userId,
            string email,
            string fullName,
            global::User.Domain.Enums.PasswordChangeKind kind,
            DateTimeOffset changedAt,
            string? traceId = null,
            CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    [Fact]
    public async Task BanUserAsync_Dispatches_UserBannedEmail()
    {
        using var dbContext = CreateInMemoryDbContext();
        var emailClient = new AdminFakeEmailNotificationClient();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance, emailNotificationClient: emailClient);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "violation@nexus.local",
            PasswordHash = "hash",
            FirstName = "John",
            LastName = "Doe",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var dto = new BanAdminUserDto { Reason = "Terms of Service violation" };
        var response = await service.BanUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.Equal("Banned", response.Status);
        Assert.Single(emailClient.BannedEmails);
        Assert.Equal("violation@nexus.local", emailClient.BannedEmails[0].Email);
        Assert.Equal("John Doe", emailClient.BannedEmails[0].FullName);
        Assert.Equal("Terms of Service violation", emailClient.BannedEmails[0].Reason);
    }

    [Fact]
    public async Task UnbanUserAsync_Dispatches_UserUnbannedEmail()
    {
        using var dbContext = CreateInMemoryDbContext();
        var emailClient = new AdminFakeEmailNotificationClient();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance, emailNotificationClient: emailClient);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "appealed@nexus.local",
            PasswordHash = "hash",
            FirstName = "Jane",
            LastName = "Smith",
            Status = UserStatus.Banned,
            EmailVerifiedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();

        var dto = new UnbanAdminUserDto { Reason = "Appeal accepted after investigation" };
        var response = await service.UnbanUserAsync(userId, dto, adminId, CancellationToken.None);

        Assert.Equal("Active", response.Status);
        Assert.Single(emailClient.UnbannedEmails);
        Assert.Equal("appealed@nexus.local", emailClient.UnbannedEmails[0].Email);
        Assert.Equal("Jane Smith", emailClient.UnbannedEmails[0].FullName);
        Assert.Equal("Appeal accepted after investigation", emailClient.UnbannedEmails[0].Reason);
    }

    [Fact]
    public async Task GetUsersAsync_And_GetUserDetailAsync_WhenSellerReputationAdjusted_ReturnsSellerReputationFields()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var sellerRole = new Role { Id = Guid.NewGuid(), RoleCode = RoleType.Seller, RoleName = "Seller" };
        dbContext.Roles.Add(sellerRole);

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = "seller.rep@nexus.local",
            PasswordHash = "hash",
            FirstName = "Minh",
            LastName = "Tran",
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
            SellerScore = 85,
            SellerTrustLevel = TrustLevel.Excellent
        };
        dbContext.ReputationScores.Add(repScore);

        var repLog = new ReputationLog
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TargetRole = TargetRole.Seller,
            ChangeAmount = 35,
            ScoreAfter = 85,
            Reason = ReputationChangeReason.ManualAdjustment,
            Note = "Manual reputation boost by Admin",
            CreatedAt = DateTimeOffset.UtcNow
        };
        dbContext.ReputationLogs.Add(repLog);

        await dbContext.SaveChangesAsync();

        // 1. Verify GetUsersAsync list
        var listResult = await service.GetUsersAsync(keyword: "seller.rep", cancellationToken: CancellationToken.None);
        Assert.Single(listResult.Items);
        var listItem = listResult.Items[0];
        Assert.Equal(50, listItem.ReputationScore);
        Assert.Equal("Standard", listItem.TrustLevel);
        Assert.Equal(85, listItem.SellerReputationScore);
        Assert.Equal("Excellent", listItem.SellerTrustLevel);
        Assert.True(listItem.IsSeller);

        // 2. Verify GetUserDetailAsync
        var detailResult = await service.GetUserDetailAsync(userId, CancellationToken.None);
        Assert.Equal(50, detailResult.ReputationScore);
        Assert.Equal("Standard", detailResult.TrustLevel);
        Assert.Equal(85, detailResult.SellerReputationScore);
        Assert.Equal("Excellent", detailResult.SellerTrustLevel);
        Assert.True(detailResult.IsSeller);
        Assert.Single(detailResult.ReputationLogs);
        Assert.Equal("Seller", detailResult.ReputationLogs[0].TargetRole);
        Assert.Equal(35, detailResult.ReputationLogs[0].ChangeAmount);
        Assert.Equal(85, detailResult.ReputationLogs[0].ScoreAfter);
        Assert.Equal("Manual reputation boost by Admin", detailResult.ReputationLogs[0].Note);
    }

    [Fact]
    public async Task RemoveUserAvatarAsync_ClearsAvatarAndWritesAuditLog()
    {
        using var dbContext = CreateInMemoryDbContext();
        var service = new AdminUserService(dbContext, NullLogger<AdminUserService>.Instance);

        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = userId,
            Email = "bad.avatar@nexus.local",
            PasswordHash = "hash",
            FirstName = "Bad",
            LastName = "Avatar",
            AvatarUrl = "https://cdn.nexus.local/avatars/weapon.png",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var result = await service.RemoveUserAvatarAsync(
            userId,
            new RemoveAdminUserAvatarDto { Reason = "Violating avatar", ApplyPenalty = true },
            adminId,
            CancellationToken.None);

        var updated = await dbContext.Users.FindAsync(userId);
        Assert.NotNull(updated);
        Assert.Null(updated!.AvatarUrl);
        Assert.True(result.PenaltyApplied);
        Assert.Equal("Violating avatar", result.Reason);
        Assert.Single(dbContext.AuditLogs);
        Assert.Equal(1, dbContext.UserPenalties.Count());
    }
}
