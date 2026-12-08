namespace User.Tests;

using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using User.Application.Interfaces;
using User.Application.Models;
using User.Application.Services.Auth;
using User.Domain.Enums;
using User.Domain.Exceptions;
using User.Infrastructure.Persistence;
using User.Infrastructure.Services.Redis;
using Xunit;

public sealed class AuthServiceTests
{
    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: $"user_test_db_{Guid.NewGuid():N}")
            .Options;

        return new AppDbContext(options);
    }

    [Theory]
    [InlineData(null, 50, TrustLevel.Standard)]
    [InlineData("82", 82, TrustLevel.Good)]
    [InlineData("0", 0, TrustLevel.Untrusted)]
    [InlineData("101", 50, TrustLevel.Standard)]
    public async Task RegisterAsync_creates_user_with_pending_verification_and_buyer_role(string? configuredScore, int expectedScore, TrustLevel expectedLevel)
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);
        if (configuredScore is not null)
        {
            dbContext.SystemConfigs.Add(new Domain.Entities.SystemConfig
            {
                ConfigKey = "DEFAULT_REPUTATION_SCORE",
                ConfigValue = configuredScore,
                DataType = ConfigDataType.Int
            });
            await dbContext.SaveChangesAsync();
        }

        var dto = new RegisterDto(
            Email: "buyer01@nexus.local",
            Password: "Password123!",
            FirstName: "Nguyen",
            LastName: "Van A",
            PhoneNumber: "0901234567"
        );

        var user = await authService.RegisterAsync(dto);

        Assert.NotNull(user);
        Assert.Equal("buyer01@nexus.local", user.Email);
        Assert.Equal(UserStatus.PendingVerification, user.Status);
        Assert.True(BCrypt.Net.BCrypt.Verify("Password123!", user.PasswordHash));
        var reputation = await dbContext.ReputationScores.SingleAsync(row => row.UserId == user.Id);
        Assert.Equal(expectedScore, reputation.CurrentScore);
        Assert.Equal(expectedLevel, reputation.TrustLevel);
        Assert.Equal(50, reputation.SellerScore);

        // Verify OTP is saved in Redis
        var savedOtp = await otpService.GetOtpAsync("buyer01@nexus.local");
        Assert.NotNull(savedOtp);
        Assert.Equal(OtpStatus.Active, savedOtp.Status);
        Assert.Equal(6, savedOtp.Code.Length);
    }

    [Fact]
    public async Task RegisterAsync_dispatches_otp_email_via_notification_client_when_provided()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var emailClient = new TestEmailNotificationClient();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, null, emailClient);

        var dto = new RegisterDto(
            Email: "event.buyer@nexus.local",
            Password: "Password123!",
            FirstName: "Nguyen",
            LastName: "Van Event",
            PhoneNumber: "0909999999"
        );

        var user = await authService.RegisterAsync(dto);

        Assert.NotNull(user);
        Assert.Single(emailClient.SentEmails);
        var sentEmail = emailClient.SentEmails[0];
        Assert.Equal("event.buyer@nexus.local", sentEmail.Email);
        Assert.Equal("Nguyen Van Event", sentEmail.FullName);
        Assert.Equal(6, sentEmail.OtpCode.Length);
        Assert.Equal(5, sentEmail.ExpiresInMinutes);
        Assert.Equal("registration", Assert.Single(emailClient.SentPurposes));
    }

    [Fact]
    public async Task ResendOtpAsync_dispatches_otp_email_via_notification_client_when_provided()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var emailClient = new TestEmailNotificationClient();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, null, emailClient);

        var dto = new RegisterDto(
            Email: "resend.event@nexus.local",
            Password: "Password123!",
            FirstName: "Tran",
            LastName: "Thi Event"
        );

        await authService.RegisterAsync(dto);
        emailClient.SentEmails.Clear();

        var success = await authService.ResendOtpAsync("resend.event@nexus.local");

        Assert.True(success);
        Assert.Single(emailClient.SentEmails);
        var sentEmail = emailClient.SentEmails[0];
        Assert.Equal("resend.event@nexus.local", sentEmail.Email);
        Assert.Equal("Tran Thi Event", sentEmail.FullName);
        Assert.Equal(6, sentEmail.OtpCode.Length);
    }

    [Fact]
    public async Task RegisterTestUserAsync_creates_pending_buyer_and_dispatches_otp()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var emailClient = new TestEmailNotificationClient();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, null, emailClient);

        var request = new RegisterTestApiRequest(
            Email: "test.buyer@nexus.local",
            Password: "SecurePassword123!"
        );

        var response = await authService.RegisterTestUserAsync(request);

        Assert.NotNull(response);
        Assert.True(response.Success);
        Assert.Equal("test.buyer@nexus.local", response.Email);
        Assert.Equal("PendingVerification", response.Status);
        Assert.Equal("Buyer", response.Role);
        Assert.True(response.OtpSent);
        Assert.Equal(300, response.OtpExpiresIn);

        // Verify entity in DB
        var user = await dbContext.Users
            .FirstOrDefaultAsync(u => u.Email == "test.buyer@nexus.local");

        Assert.NotNull(user);
        Assert.Equal(UserStatus.PendingVerification, user.Status);
        Assert.NotEqual(Guid.Empty, user.RoleId);
        Assert.Equal(RoleType.Buyer, user.Role?.RoleCode);

        // Verify OTP is saved in Redis
        var savedOtp = await otpService.GetOtpAsync("test.buyer@nexus.local");
        Assert.NotNull(savedOtp);
        Assert.Equal(OtpStatus.Active, savedOtp.Status);
        Assert.Equal(6, savedOtp.Code.Length);

        // Verify email notification dispatched
        Assert.Single(emailClient.SentEmails);
        var sentEmail = emailClient.SentEmails[0];
        Assert.Equal("test.buyer@nexus.local", sentEmail.Email);
        Assert.Equal(6, sentEmail.OtpCode.Length);
        Assert.Equal(5, sentEmail.ExpiresInMinutes);
    }

    [Fact]
    public async Task RegisterAsync_throws_when_email_already_registered_and_active()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("active@nexus.local", "Password123!", "Le", "Van B");
        var user = await authService.RegisterAsync(dto);

        // Activate user
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        // Re-register with the same email
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.RegisterAsync(dto));
        Assert.Equal("EMAIL_ALREADY_EXISTS", ex.ErrorCode);
        Assert.Equal("Email is already registered in the system.", ex.Message);
    }

    [Fact]
    public async Task RegisterAsync_throws_when_email_belongs_to_banned_account()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("banned.register@nexus.local", "Password123!", "Le", "Van Banned");
        var user = await authService.RegisterAsync(dto);
        user.Status = UserStatus.Banned;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.RegisterAsync(dto));
        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task ResendOtpAsync_throws_when_user_is_banned()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("banned.resend@nexus.local", "Password123!", "Le", "Van Banned");
        var user = await authService.RegisterAsync(dto);
        user.Status = UserStatus.Banned;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.ResendOtpAsync(dto.Email));
        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task VerifyOtpAsync_throws_when_user_is_banned_and_keeps_status()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("banned.verify@nexus.local", "Password123!", "Le", "Van Banned");
        var user = await authService.RegisterAsync(dto);
        var otp = (await otpService.GetOtpAsync(dto.Email))!.Code;
        user.Status = UserStatus.Banned;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.VerifyOtpAsync(dto.Email, otp));
        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);

        var reloaded = await dbContext.Users.FirstAsync(u => u.Email == dto.Email);
        Assert.Equal(UserStatus.Banned, reloaded.Status);
    }

    [Fact]
    public async Task RegisterAsync_re_register_unverified_account_invalidates_previous_otp()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("unverified@nexus.local", "OldPassword123!", "Tran", "Van C");
        await authService.RegisterAsync(dto);

        var firstOtp = (await otpService.GetOtpAsync("unverified@nexus.local"))!.Code;

        // Re-register with new password when account is unverified
        var updateDto = new RegisterDto("unverified@nexus.local", "NewPassword456!", "Tran", "Van C");
        await authService.RegisterAsync(updateDto);

        var updatedUser = await dbContext.Users.FirstOrDefaultAsync(u => u.Email == "unverified@nexus.local");
        Assert.NotNull(updatedUser);
        Assert.Equal(UserStatus.PendingVerification, updatedUser.Status);
        Assert.True(BCrypt.Net.BCrypt.Verify("NewPassword456!", updatedUser.PasswordHash));

        // New OTP is generated and differs from old OTP
        var secondOtp = (await otpService.GetOtpAsync("unverified@nexus.local"))!.Code;
        Assert.NotNull(secondOtp);
        Assert.Equal(OtpStatus.Active, (await otpService.GetOtpAsync("unverified@nexus.local"))!.Status);
    }

    [Fact]
    public async Task VerifyOtpAsync_activates_account_and_marks_otp_consumed()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("verify@nexus.local", "Password123!", "Pham", "Van D");
        await authService.RegisterAsync(dto);

        var otp = (await otpService.GetOtpAsync("verify@nexus.local"))!.Code;

        var verifiedUser = await authService.VerifyOtpAsync("verify@nexus.local", otp);

        Assert.Equal(UserStatus.Active, verifiedUser.Status);
        Assert.NotNull(verifiedUser.EmailVerifiedAt);

        // OTP in Redis transitions to Consumed status (replay protection)
        var consumedOtp = await otpService.GetOtpAsync("verify@nexus.local");
        Assert.NotNull(consumedOtp);
        Assert.Equal(OtpStatus.Consumed, consumedOtp.Status);
        Assert.NotNull(consumedOtp.ConsumedAt);
    }
    [Fact]
    public async Task VerifyOtpAsync_throws_when_otp_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("wrongotp@nexus.local", "Password123!", "Hoang", "Van E");
        await authService.RegisterAsync(dto);

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.VerifyOtpAsync("wrongotp@nexus.local", "000000"));
        Assert.Equal("OTP_INVALID", ex.ErrorCode);
        Assert.Equal("OTP code is invalid.", ex.Message);
    }

    [Fact]
    public async Task VerifyOtpAsync_throws_when_otp_already_consumed()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("replay@nexus.local", "Password123!", "Do", "Van F");
        await authService.RegisterAsync(dto);

        var otp = (await otpService.GetOtpAsync("replay@nexus.local"))!.Code;

        // Initial verification succeeds
        await authService.VerifyOtpAsync("replay@nexus.local", otp);

        // Reset user status to PendingVerification to test replay protection with consumed OTP
        var user = await dbContext.Users.FirstAsync(u => u.Email == "replay@nexus.local");
        user.Status = UserStatus.PendingVerification;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.VerifyOtpAsync("replay@nexus.local", otp));
        Assert.Equal("OTP_ALREADY_USED", ex.ErrorCode);
        Assert.Equal("This OTP code has already been used.", ex.Message);
    }

    [Fact]
    public async Task VerifyOtpAsync_throws_when_otp_already_used_for_active_user()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("replayactive@nexus.local", "Password123!", "Do", "Van Replay");
        await authService.RegisterAsync(dto);

        var otp = (await otpService.GetOtpAsync("replayactive@nexus.local"))!.Code;

        var verifiedUser = await authService.VerifyOtpAsync("replayactive@nexus.local", otp);
        Assert.Equal(UserStatus.Active, verifiedUser.Status);

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.VerifyOtpAsync("replayactive@nexus.local", otp));
        Assert.Equal("OTP_ALREADY_USED", ex.ErrorCode);
        Assert.Equal("This OTP code has already been used.", ex.Message);
    }

    [Fact]
    public async Task ResendOtpAsync_generates_new_otp_and_invalidates_old_one()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("resend@nexus.local", "Password123!", "Vu", "Van G");
        await authService.RegisterAsync(dto);

        var firstOtp = (await otpService.GetOtpAsync("resend@nexus.local"))!.Code;

        var success = await authService.ResendOtpAsync("resend@nexus.local");
        Assert.True(success);

        var secondOtp = await otpService.GetOtpAsync("resend@nexus.local");
        Assert.NotNull(secondOtp);
        Assert.Equal(OtpStatus.Active, secondOtp.Status);
    }

    [Fact]
    public async Task VerifyOtpAsync_throws_when_otp_expired()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("expired@nexus.local", "Password123!", "Pham", "Expired");
        await authService.RegisterAsync(dto);

        // Invalidate OTP to simulate expiration
        await otpService.InvalidateExistingOtpsAsync("expired@nexus.local");

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.VerifyOtpAsync("expired@nexus.local", "123456"));
        Assert.Equal("OTP_EXPIRED", ex.ErrorCode);
        Assert.Equal("OTP code has expired. Please request a new code.", ex.Message);
    }

    [Fact]
    public async Task ResendOtpAsync_throws_when_user_already_verified()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto("alreadyverified@nexus.local", "Password123!", "Le", "Verified");
        var user = await authService.RegisterAsync(dto);

        var otp = (await otpService.GetOtpAsync("alreadyverified@nexus.local"))!.Code;
        await authService.VerifyOtpAsync("alreadyverified@nexus.local", otp);

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.ResendOtpAsync("alreadyverified@nexus.local"));
        Assert.Equal("USER_ALREADY_VERIFIED", ex.ErrorCode);
        Assert.Equal("User account has already been verified.", ex.Message);
    }

    [Fact]
    public async Task LoginAsync_succeeds_with_valid_credentials_and_active_account()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("login.success@nexus.local", "Password123!", "Nguyen", "Van Success");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("login.success@nexus.local", "Password123!");
        var result = await authService.LoginAsync(loginDto);

        Assert.NotNull(result);
        Assert.Equal("mock-jwt-access-token-xyz", result.AccessToken);
        Assert.Equal(user.Id.ToString(), result.User.Id);
        Assert.Contains("buyer", result.User.Roles);
        Assert.True(result.ExpiresIn > 0);
        Assert.Equal("Bearer", result.TokenType);
    }

    [Fact]
    public async Task LoginAsync_seller_role_yields_both_seller_and_buyer_roles()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var buyerRole = new Domain.Entities.Role
        {
            Id = Guid.NewGuid(),
            RoleCode = RoleType.Buyer,
            RoleName = "Buyer",
            IsActive = true
        };
        var sellerRole = new Domain.Entities.Role
        {
            Id = Guid.NewGuid(),
            RoleCode = RoleType.Seller,
            RoleName = "Seller",
            IsActive = true,
            ParentRoleId = buyerRole.Id,
            ParentRole = buyerRole
        };
        dbContext.Roles.AddRange(buyerRole, sellerRole);

        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "seller.login@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"),
            FirstName = "Seller",
            LastName = "User",
            Status = UserStatus.Active,
            RoleId = sellerRole.Id,
            Role = sellerRole
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("seller.login@nexus.local", "Password123!");
        var result = await authService.LoginAsync(loginDto);

        Assert.NotNull(result);
        Assert.Contains("seller", result.User.Roles);
        Assert.Contains("buyer", result.User.Roles);
        Assert.Contains("seller", jwtGenerator.CapturedRoles);
        Assert.Contains("buyer", jwtGenerator.CapturedRoles);
    }

    [Fact]
    public async Task LoginAsync_throws_when_password_is_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("wrongpass@nexus.local", "CorrectPassword123!", "Tran", "Van Test");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("wrongpass@nexus.local", "WrongPassword999!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("INVALID_CREDENTIALS", ex.ErrorCode);
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_throws_when_user_not_found()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var loginDto = new LoginDto("nonexistent@nexus.local", "Password123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("INVALID_CREDENTIALS", ex.ErrorCode);
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_throws_when_user_is_pending_verification()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("pending@nexus.local", "Password123!", "Le", "Pending");
        await authService.RegisterAsync(registerDto);

        var loginDto = new LoginDto("pending@nexus.local", "Password123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("ACCOUNT_NOT_VERIFIED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_PendingVerification_with_wrong_password_throws_INVALID_CREDENTIALS_anti_enumeration()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("pending.enum@nexus.local", "CorrectPassword123!", "Nguyen", "Enum");
        await authService.RegisterAsync(registerDto);

        // Wrong password on pending verification account returns 401 INVALID_CREDENTIALS, not 403
        var loginDto = new LoginDto("pending.enum@nexus.local", "WrongPassword999!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("INVALID_CREDENTIALS", ex.ErrorCode);
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_throws_when_user_is_suspended()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("banned@nexus.local", "Password123!", "Pham", "Banned");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Banned;
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("banned@nexus.local", "Password123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
        Assert.Equal("Account has been locked or banned by an administrator.", ex.Message);
    }

    [Fact]
    public async Task LoginAsync_returns_ban_reason_when_user_is_banned_with_reason()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("banned_reason@nexus.local", "Password123!", "Le", "Banned");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Banned;
        user.BanReason = "Violating platform terms and fraud";
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("banned_reason@nexus.local", "Password123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
        Assert.Equal("Account has been locked or banned by an administrator. Reason: Violating platform terms and fraud.", ex.Message);
    }

    [Fact]
    public async Task LoginAsync_prioritizes_banned_status_over_redis_lockout()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("banned_locked@nexus.local", "Password123!", "Tran", "Banned");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Banned;
        user.BanReason = "Admin penalty for auction manipulation";
        await dbContext.SaveChangesAsync();

        // Simulate admin ban setting Redis lockout key
        await otpService.LockAccountAsync("banned_locked@nexus.local", TimeSpan.FromDays(30));

        var loginDto = new LoginDto("banned_locked@nexus.local", "Password123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(loginDto));

        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
        Assert.Contains("Admin penalty for auction manipulation", ex.Message);
    }

    [Fact]
    public async Task LoginAsync_locks_account_temporarily_after_five_failed_attempts()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("lockout@nexus.local", "CorrectPassword123!", "Lock", "Out");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var wrongLoginDto = new LoginDto("lockout@nexus.local", "WrongPassword!");

        // First 4 attempts return 401 INVALID_CREDENTIALS
        for (int i = 0; i < 4; i++)
        {
            var ex401 = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(wrongLoginDto));
            Assert.Equal("INVALID_CREDENTIALS", ex401.ErrorCode);
            Assert.Equal(401, ex401.StatusCode);
        }

        // 5th attempt locks account for 30 minutes and throws 423 ACCOUNT_LOCKED_TEMPORARY
        var ex423 = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(wrongLoginDto));
        Assert.Equal("ACCOUNT_LOCKED_TEMPORARY", ex423.ErrorCode);
        Assert.Equal(423, ex423.StatusCode);

        // Subsequent attempt with correct password still blocked by lockout
        var correctLoginDto = new LoginDto("lockout@nexus.local", "CorrectPassword123!");
        var exSubsequent = await Assert.ThrowsAsync<DomainException>(() => authService.LoginAsync(correctLoginDto));
        Assert.Equal("ACCOUNT_LOCKED_TEMPORARY", exSubsequent.ErrorCode);
        Assert.Equal(423, exSubsequent.StatusCode);
    }

    [Fact]
    public async Task RegisterAsync_with_valid_username_saves_username()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto(
            Email: "user_with_name@nexus.local",
            Password: "Password123!",
            FirstName: "Nguyen",
            LastName: "Van B",
            PhoneNumber: "0909999999",
            Username: "nexususer01"
        );

        var user = await authService.RegisterAsync(dto);

        Assert.NotNull(user);
        Assert.Equal("nexususer01", user.Username);
    }

    [Fact]
    public async Task RegisterAsync_throws_when_username_already_exists()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto1 = new RegisterDto(
            Email: "user1@nexus.local",
            Password: "Password123!",
            FirstName: "User",
            LastName: "One",
            Username: "sameusername"
        );
        await authService.RegisterAsync(dto1);

        var dto2 = new RegisterDto(
            Email: "user2@nexus.local",
            Password: "Password123!",
            FirstName: "User",
            LastName: "Two",
            Username: "SAMEUSERNAME" // Case-insensitive check
        );

        var ex = await Assert.ThrowsAsync<DomainException>(() => authService.RegisterAsync(dto2));
        Assert.Equal("USERNAME_ALREADY_EXISTS", ex.ErrorCode);
    }

    [Fact]
    public async Task LoginAsync_succeeds_with_username()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto(
            Email: "login_test@nexus.local",
            Password: "Password123!",
            FirstName: "Test",
            LastName: "Login",
            Username: "testloginuser"
        );
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active; // Activate user
        await dbContext.SaveChangesAsync();

        var loginDto = new LoginDto("testloginuser", "Password123!");
        var result = await authService.LoginAsync(loginDto);

        Assert.NotNull(result);
        Assert.Equal(user.Id.ToString(), result.User.Id);
        Assert.Equal("mock-jwt-access-token-xyz", result.AccessToken);
        Assert.NotNull(result.RefreshToken);
        Assert.True(await dbContext.RefreshTokens.AnyAsync(r => r.UserId == user.Id && !r.IsRevoked));
    }

    [Fact]
    public async Task RefreshTokenAsync_succeeds_and_rotates_token()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("rotate@nexus.local", "Password123!", "Tran", "Van B");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("rotate@nexus.local", "Password123!"));
        Assert.NotNull(loginResult.RefreshToken);

        var refreshDto = new RefreshTokenDto(loginResult.RefreshToken!);
        var refreshResult = await authService.RefreshTokenAsync(refreshDto);

        Assert.NotNull(refreshResult);
        Assert.Equal("mock-jwt-access-token-xyz", refreshResult.AccessToken);
        Assert.NotEqual(loginResult.RefreshToken, refreshResult.RefreshToken);
        Assert.True(refreshResult.ExpiresIn > 0);

        // Verify old Refresh Token has been revoked
        var oldTokens = await dbContext.RefreshTokens.Where(t => t.UserId == user.Id && t.IsRevoked).ToListAsync();
        Assert.Single(oldTokens);
        Assert.NotNull(oldTokens[0].RevokedAt);

        // Verify new Refresh Token is active
        var activeTokens = await dbContext.RefreshTokens.Where(t => t.UserId == user.Id && !t.IsRevoked).ToListAsync();
        Assert.Single(activeTokens);
    }

    [Fact]
    public async Task RefreshTokenAsync_throws_when_token_is_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.RefreshTokenAsync(new RefreshTokenDto("non-existent-token-value")));

        Assert.Equal("INVALID_REFRESH_TOKEN", ex.ErrorCode);
        Assert.Equal("Invalid refresh token.", ex.Message);
    }

    [Fact]
    public async Task RefreshTokenAsync_throws_when_token_is_expired()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("expired@nexus.local", "Password123!", "Nguyen", "Van C");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("expired@nexus.local", "Password123!"));
        var tokenEntity = await dbContext.RefreshTokens.FirstAsync(t => t.UserId == user.Id);

        // Expire token
        tokenEntity.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.RefreshTokenAsync(new RefreshTokenDto(loginResult.RefreshToken!)));

        Assert.Equal("REFRESH_TOKEN_EXPIRED", ex.ErrorCode);
        Assert.Equal("Refresh token has expired.", ex.Message);
    }

    [Fact]
    public async Task RefreshTokenAsync_throws_when_token_is_revoked()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("revoked@nexus.local", "Password123!", "Le", "Van D");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("revoked@nexus.local", "Password123!"));
        var tokenEntity = await dbContext.RefreshTokens.FirstAsync(t => t.UserId == user.Id);

        // Manually revoke token
        tokenEntity.IsRevoked = true;
        tokenEntity.RevokedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.RefreshTokenAsync(new RefreshTokenDto(loginResult.RefreshToken!)));

        Assert.Equal("REFRESH_TOKEN_REVOKED", ex.ErrorCode);
        Assert.Equal("Refresh token has been revoked.", ex.Message);
    }

    [Fact]
    public async Task RefreshTokenAsync_throws_and_revokes_when_user_is_banned()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("banned@nexus.local", "Password123!", "Banned", "User");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("banned@nexus.local", "Password123!"));

        // Ban user account
        user.Status = UserStatus.Banned;
        await dbContext.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.RefreshTokenAsync(new RefreshTokenDto(loginResult.RefreshToken!)));

        Assert.Equal("USER_BANNED", ex.ErrorCode);
        Assert.Equal("User account has been banned.", ex.Message);

        // Verify token has been revoked in DB
        var tokenEntity = await dbContext.RefreshTokens.FirstAsync(t => t.UserId == user.Id);
        Assert.True(tokenEntity.IsRevoked);
        Assert.NotNull(tokenEntity.RevokedAt);
    }

    [Fact]
    public async Task LogoutAsync_succeeds_and_revokes_token()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("logout_test@nexus.local", "Password123!", "Le", "Van E");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("logout_test@nexus.local", "Password123!"));
        Assert.NotNull(loginResult.RefreshToken);

        var result = await authService.LogoutAsync(loginResult.RefreshToken);
        Assert.True(result);

        var tokenEntity = await dbContext.RefreshTokens.FirstAsync(t => t.UserId == user.Id);
        Assert.True(tokenEntity.IsRevoked);
        Assert.NotNull(tokenEntity.RevokedAt);
    }

    [Fact]
    public async Task LogoutAsync_is_idempotent_when_token_already_revoked()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var registerDto = new RegisterDto("idempotent@nexus.local", "Password123!", "Pham", "Van F");
        var user = await authService.RegisterAsync(registerDto);
        user.Status = UserStatus.Active;
        await dbContext.SaveChangesAsync();

        var loginResult = await authService.LoginAsync(new LoginDto("idempotent@nexus.local", "Password123!"));
        
        // First logout
        var firstResult = await authService.LogoutAsync(loginResult.RefreshToken!);
        Assert.True(firstResult);

        // Second logout (idempotent)
        var secondResult = await authService.LogoutAsync(loginResult.RefreshToken!);
        Assert.True(secondResult);
    }

    [Fact]
    public async Task LogoutAsync_throws_when_token_is_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LogoutAsync("non-existent-refresh-token-xyz"));

        Assert.Equal("INVALID_REFRESH_TOKEN", ex.ErrorCode);
        Assert.Equal("Invalid refresh token.", ex.Message);
    }

    [Fact]
    public async Task LogoutAsync_throws_when_token_is_empty()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.LogoutAsync("   "));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
        Assert.Equal("Refresh token is required.", ex.Message);
    }

    [Fact]
    public async Task LogoutAllAsync_revokes_all_active_tokens_for_user()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId1 = Guid.NewGuid();
        var userId2 = Guid.NewGuid();

        // 2 active tokens + 1 revoked token for user 1
        dbContext.RefreshTokens.AddRange(
            new Domain.Entities.RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId1,
                TokenHash = "hash1",
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                IsRevoked = false
            },
            new Domain.Entities.RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId1,
                TokenHash = "hash2",
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                IsRevoked = false
            },
            new Domain.Entities.RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId1,
                TokenHash = "hash3",
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                IsRevoked = true,
                RevokedAt = DateTimeOffset.UtcNow.AddHours(-1)
            },
            // Active token for user 2 (unaffected)
            new Domain.Entities.RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId2,
                TokenHash = "hash4",
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                IsRevoked = false
            }
        );
        await dbContext.SaveChangesAsync();

        var countRevoked = await authService.LogoutAllAsync(userId1);
        Assert.Equal(2, countRevoked);

        // Verify all tokens for user 1 have been revoked
        var user1Tokens = await dbContext.RefreshTokens.Where(t => t.UserId == userId1).ToListAsync();
        Assert.All(user1Tokens, t => Assert.True(t.IsRevoked));

        // User 2 token remains active
        var user2Token = await dbContext.RefreshTokens.FirstAsync(t => t.UserId == userId2);
        Assert.False(user2Token.IsRevoked);
    }

    [Fact]
    public async Task LogoutAllAsync_throws_when_user_id_is_empty()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.LogoutAllAsync(Guid.Empty));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
        Assert.Equal("User identifier is required.", ex.Message);
    }

    [Fact]
    public async Task ForgotPasswordAsync_when_user_exists_generates_otp_and_returns_success()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var email = "forgot_user@nexus.local";
        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed_pw",
            FirstName = "Forgot",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            IsDeleted = false
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var result = await authService.ForgotPasswordAsync(new ForgotPasswordDto(email));

        Assert.NotNull(result);
        Assert.Equal(email, result.Email);
        Assert.Equal(600, result.OtpExpiresIn);
        Assert.Equal("If the email exists in our system, password reset instructions have been sent.", result.Message);

        var storedOtp = await otpService.GetOtpAsync(email, purpose: "password_reset");
        Assert.NotNull(storedOtp);
        Assert.Equal(6, storedOtp.Code.Length);
        Assert.Equal(OtpStatus.Active, storedOtp.Status);
    }

    [Fact]
    public async Task ForgotPasswordAsync_when_user_not_found_returns_generic_success_without_throwing()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var nonExistentEmail = "ghost@nexus.local";
        var result = await authService.ForgotPasswordAsync(new ForgotPasswordDto(nonExistentEmail));

        Assert.NotNull(result);
        Assert.Equal(nonExistentEmail, result.Email);
        Assert.Equal("If the email exists in our system, password reset instructions have been sent.", result.Message);

        // Ensure no OTP is generated in Redis for non-existent email
        var storedOtp = await otpService.GetOtpAsync(nonExistentEmail, purpose: "password_reset");
        Assert.Null(storedOtp);
    }

    [Fact]
    public async Task ForgotPasswordAsync_when_user_banned_returns_generic_success_without_otp()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var bannedEmail = "banned@nexus.local";
        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = bannedEmail,
            PasswordHash = "hashed_pw",
            FirstName = "Banned",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Banned,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            IsDeleted = false
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var result = await authService.ForgotPasswordAsync(new ForgotPasswordDto(bannedEmail));

        Assert.NotNull(result);
        Assert.Equal(bannedEmail, result.Email);
        Assert.Equal("If the email exists in our system, password reset instructions have been sent.", result.Message);

        var storedOtp = await otpService.GetOtpAsync(bannedEmail, purpose: "password_reset");
        Assert.Null(storedOtp);
    }

    [Fact]
    public async Task ForgotPasswordAsync_when_email_empty_throws_business_rule_exception()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ForgotPasswordAsync(new ForgotPasswordDto("   ")));

        Assert.Equal("VAL_INVALID_EMAIL", ex.ErrorCode);
        Assert.Equal("Email address is required.", ex.Message);
    }

    [Fact]
    public async Task ForgotPasswordAsync_when_email_format_invalid_throws_business_rule_exception()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ForgotPasswordAsync(new ForgotPasswordDto("invalid-email-format")));

        Assert.Equal("VAL_INVALID_EMAIL", ex.ErrorCode);
        Assert.Equal("Email address format is invalid.", ex.Message);
    }

    [Fact]
    public async Task ResetPasswordAsync_succeeds_when_valid_otp_and_passwords()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var email = "reset_user@nexus.local";
        var userId = Guid.NewGuid();
        var oldHash = BCrypt.Net.BCrypt.HashPassword("OldPassword123");

        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = email,
            PasswordHash = oldHash,
            FirstName = "Reset",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            IsDeleted = false
        };
        dbContext.Users.Add(user);

        // Create 2 active refresh tokens
        dbContext.RefreshTokens.Add(new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "token_hash_1",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        dbContext.RefreshTokens.Add(new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "token_hash_2",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });

        await dbContext.SaveChangesAsync();

        // Save OTP to Redis
        var otpCode = "654321";
        await otpService.SaveOtpAsync(email, otpCode, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), purpose: "password_reset");

        var dto = new ResetPasswordDto(email, otpCode, "NewPassword123!", "NewPassword123!");
        var result = await authService.ResetPasswordAsync(dto);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Equal("Password has been reset successfully.", result.Message);

        // Verify password in DB was changed and matches new BCrypt hash
        var dbUser = await dbContext.Users.FindAsync(userId);
        Assert.NotNull(dbUser);
        Assert.NotEqual(oldHash, dbUser.PasswordHash);
        Assert.True(BCrypt.Net.BCrypt.Verify("NewPassword123!", dbUser.PasswordHash));

        // Verify OTP transitioned to Consumed status
        var storedOtp = await otpService.GetOtpAsync(email, purpose: "password_reset");
        Assert.NotNull(storedOtp);
        Assert.Equal(OtpStatus.Consumed, storedOtp.Status);

        // Verify all old refresh tokens have been revoked
        var tokens = await dbContext.RefreshTokens.Where(t => t.UserId == userId).ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t => Assert.True(t.IsRevoked));
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_otp_expired_or_not_found()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var email = "no_otp@nexus.local";
        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed",
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new ResetPasswordDto(email, "123456", "NewPassword123!", "NewPassword123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("OTP_EXPIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_otp_code_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var email = "wrong_otp@nexus.local";
        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed",
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        await otpService.SaveOtpAsync(email, "111222", TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), purpose: "password_reset");

        var dto = new ResetPasswordDto(email, "999888", "NewPassword123!", "NewPassword123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("OTP_INVALID", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_otp_already_consumed()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var email = "consumed_otp@nexus.local";
        var user = new Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = email,
            PasswordHash = "hashed",
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        await otpService.SaveOtpAsync(email, "123456", TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), purpose: "password_reset");
        await otpService.MarkOtpConsumedAsync(email, purpose: "password_reset");

        var dto = new ResetPasswordDto(email, "123456", "NewPassword123!", "NewPassword123!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("OTP_ALREADY_USED", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_password_mismatch()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new ResetPasswordDto("mismatch@nexus.local", "123456", "PasswordA123", "PasswordB123");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("VAL_PASSWORD_MISMATCH", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_password_too_short()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new ResetPasswordDto("short@nexus.local", "123456", "short", "short");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("VAL_INVALID_PASSWORD", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_user_not_found()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new ResetPasswordDto("nonexistent@nexus.local", "123456", "ValidPass123", "ValidPass123");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task ResetPasswordAsync_throws_when_otp_format_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new ResetPasswordDto("test@nexus.local", "12ab", "ValidPass123", "ValidPass123");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ResetPasswordAsync(dto));

        Assert.Equal("VAL_INVALID_OTP", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_succeeds_when_valid_credentials()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "change_pass@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("OldPassword123!"),
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);

        // Add 2 active refresh tokens
        var token1 = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash1",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var token2 = new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = "hash2",
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
            IsRevoked = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.RefreshTokens.AddRange(token1, token2);
        await dbContext.SaveChangesAsync();

        var dto = new ChangePasswordDto("OldPassword123!", "NewSecretPass456!", "NewSecretPass456!");
        var result = await authService.ChangePasswordAsync(userId, dto);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Equal("Password changed successfully.", result.Message);

        // Verify new password is hashed with BCrypt
        var updatedUser = await dbContext.Users.FindAsync(userId);
        Assert.NotNull(updatedUser);
        Assert.True(BCrypt.Net.BCrypt.Verify("NewSecretPass456!", updatedUser.PasswordHash));
        Assert.False(BCrypt.Net.BCrypt.Verify("OldPassword123!", updatedUser.PasswordHash));

        // Verify all old refresh tokens have been revoked
        var activeTokens = await dbContext.RefreshTokens.Where(t => t.UserId == userId && !t.IsRevoked).ToListAsync();
        Assert.Empty(activeTokens);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_old_password_incorrect()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "wrong_old_pass@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("ActualOldPassword123!"),
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new ChangePasswordDto("IncorrectOldPassword!", "NewSecretPass456!", "NewSecretPass456!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("INVALID_CREDENTIALS", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_new_password_same_as_old()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "same_pass@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("SamePassword123!"),
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new ChangePasswordDto("SamePassword123!", "SamePassword123!", "SamePassword123!");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("VAL_SAME_PASSWORD", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_confirm_password_mismatch()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var dto = new ChangePasswordDto("OldPassword123!", "NewSecretPass456!", "DifferentPass789!");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("VAL_PASSWORD_MISMATCH", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_new_password_too_short()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var dto = new ChangePasswordDto("OldPassword123!", "short", "short");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("VAL_INVALID_PASSWORD", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_old_password_empty()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var dto = new ChangePasswordDto("", "NewSecretPass456!", "NewSecretPass456!");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("VAL_INVALID_PASSWORD", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_user_id_is_empty()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new ChangePasswordDto("OldPassword123!", "NewSecretPass456!", "NewSecretPass456!");
        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.ChangePasswordAsync(Guid.Empty, dto));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_user_not_found()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var nonExistentUserId = Guid.NewGuid();
        var dto = new ChangePasswordDto("OldPassword123!", "NewSecretPass456!", "NewSecretPass456!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ChangePasswordAsync(nonExistentUserId, dto));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_when_user_is_banned()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var userId = Guid.NewGuid();
        var user = new Domain.Entities.User
        {
            Id = userId,
            Email = "banned_user@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("OldPassword123!"),
            FirstName = "Test",
            LastName = "User",
            Status = Domain.Enums.UserStatus.Banned,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync();

        var dto = new ChangePasswordDto("OldPassword123!", "NewSecretPass456!", "NewSecretPass456!");
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ChangePasswordAsync(userId, dto));

        Assert.Equal("USER_BANNED", ex.ErrorCode);
    }

    [Fact]
    public async Task ResendOtpAsync_throws_OTP_COOLDOWN_ACTIVE_when_called_within_cooldown_window()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto(
            Email: "cooldown.test@nexus.local",
            Password: "Password123!",
            FirstName: "Cooldown",
            LastName: "Tester"
        );
        await authService.RegisterAsync(dto);

        // First resend succeeds and sets cooldown
        var success = await authService.ResendOtpAsync("cooldown.test@nexus.local");
        Assert.True(success);

        // Immediate second resend throws OTP_COOLDOWN_ACTIVE (HTTP 429)
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ResendOtpAsync("cooldown.test@nexus.local"));

        Assert.Equal("OTP_COOLDOWN_ACTIVE", ex.ErrorCode);
        Assert.Equal(429, ex.StatusCode);
    }

    [Fact]
    public async Task VerifyOtpAsync_throws_OTP_MAX_ATTEMPTS_EXCEEDED_on_5th_failed_attempt_and_invalidates_otp()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var dto = new RegisterDto(
            Email: "bruteforce.test@nexus.local",
            Password: "Password123!",
            FirstName: "Brute",
            LastName: "Force"
        );
        await authService.RegisterAsync(dto);

        // Attempts 1 to 4: OTP_INVALID
        for (var i = 1; i <= 4; i++)
        {
            var exInvalid = await Assert.ThrowsAsync<DomainException>(() =>
                authService.VerifyOtpAsync("bruteforce.test@nexus.local", "000000"));
            Assert.Equal("OTP_INVALID", exInvalid.ErrorCode);
        }

        // Attempt 5: OTP_MAX_ATTEMPTS_EXCEEDED
        var exExceeded = await Assert.ThrowsAsync<DomainException>(() =>
            authService.VerifyOtpAsync("bruteforce.test@nexus.local", "000000"));
        Assert.Equal("OTP_MAX_ATTEMPTS_EXCEEDED", exExceeded.ErrorCode);

        // Subsequent attempt: OTP_EXPIRED (because OTP was invalidated)
        var exExpired = await Assert.ThrowsAsync<DomainException>(() =>
            authService.VerifyOtpAsync("bruteforce.test@nexus.local", "000000"));
        Assert.Equal("OTP_EXPIRED", exExpired.ErrorCode);
    }

    private sealed class TestJwtTokenGenerator : IJwtTokenGenerator
    {
        public System.Collections.Generic.List<string> CapturedRoles { get; } = new();

        public string GenerateToken(Domain.Entities.User user, System.Collections.Generic.IEnumerable<string> roles, System.Collections.Generic.IEnumerable<string>? permissions, out DateTime expiresAt)
        {
            CapturedRoles.Clear();
            CapturedRoles.AddRange(roles);
            expiresAt = DateTime.UtcNow.AddMinutes(120);
            return "mock-jwt-access-token-xyz";
        }
    }

    private sealed class TestRedisOtpService : IRedisOtpService
    {
        private readonly ConcurrentDictionary<string, OtpEntry> _storage = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _loginAttempts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTimeOffset> _lockouts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _otpAttempts = new(StringComparer.OrdinalIgnoreCase);

        private static string Key(string email, string purpose) => $"{purpose}:{email}";

        public Task SaveOtpAsync(string email, string code, TimeSpan validityDuration, TimeSpan retentionDuration, string purpose = "registration")
        {
            _storage[Key(email, purpose)] = new OtpEntry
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
            _storage.TryGetValue(Key(email, purpose), out var entry);
            return Task.FromResult(entry);
        }

        public Task MarkOtpConsumedAsync(string email, string purpose = "registration")
        {
            if (_storage.TryGetValue(Key(email, purpose), out var entry))
            {
                entry.Status = OtpStatus.Consumed;
                entry.ConsumedAt = DateTimeOffset.UtcNow;
            }
            return Task.CompletedTask;
        }

        public Task InvalidateExistingOtpsAsync(string email, string purpose = "registration")
        {
            if (_storage.TryGetValue(Key(email, purpose), out var entry) && entry.Status == OtpStatus.Active)
            {
                entry.Status = OtpStatus.Expired;
            }
            _otpAttempts.TryRemove(Key(email, purpose), out _);
            return Task.CompletedTask;
        }

        public Task<bool> IsCooldownActiveAsync(string email, string purpose = "registration")
        {
            if (_cooldowns.TryGetValue(Key(email, purpose), out var expiresAt))
            {
                if (DateTimeOffset.UtcNow < expiresAt) return Task.FromResult(true);
                _cooldowns.TryRemove(Key(email, purpose), out _);
            }
            return Task.FromResult(false);
        }

        public Task SetCooldownAsync(string email, TimeSpan duration, string purpose = "registration")
        {
            _cooldowns[Key(email, purpose)] = DateTimeOffset.UtcNow.Add(duration);
            return Task.CompletedTask;
        }

        public Task<int> IncrementOtpAttemptsAsync(string email, TimeSpan window, string purpose = "registration")
        {
            var attempts = _otpAttempts.AddOrUpdate(Key(email, purpose), 1, (_, current) => current + 1);
            return Task.FromResult(attempts);
        }

        public Task ResetOtpAttemptsAsync(string email, string purpose = "registration")
        {
            _otpAttempts.TryRemove(Key(email, purpose), out _);
            return Task.CompletedTask;
        }

        public Task<int> IncrementLoginAttemptsAsync(string identifier, TimeSpan window)
        {
            var attempts = _loginAttempts.AddOrUpdate(identifier, 1, (_, current) => current + 1);
            return Task.FromResult(attempts);
        }

        public Task<bool> IsAccountLockedAsync(string identifier)
        {
            if (_lockouts.TryGetValue(identifier, out var expiresAt))
            {
                if (DateTimeOffset.UtcNow < expiresAt)
                {
                    return Task.FromResult(true);
                }
                _lockouts.TryRemove(identifier, out _);
            }
            return Task.FromResult(false);
        }

        public Task LockAccountAsync(string identifier, TimeSpan duration)
        {
            _lockouts[identifier] = DateTimeOffset.UtcNow.Add(duration);
            return Task.CompletedTask;
        }

        public Task ResetLoginAttemptsAsync(string identifier)
        {
            _loginAttempts.TryRemove(identifier, out _);
            _lockouts.TryRemove(identifier, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class TestEmailNotificationClient : IEmailNotificationClient
    {
        public System.Collections.Generic.List<(string Email, string FullName, string OtpCode, int ExpiresInMinutes)> SentEmails { get; } = new();
        public System.Collections.Generic.List<string?> SentPurposes { get; } = new();
        public System.Collections.Generic.List<(string SourceEventId, Guid UserId, string Email, string FullName, PasswordChangeKind Kind, DateTimeOffset ChangedAt)> SentPasswordChanges { get; } = new();

        public Task<bool> SendOtpEmailAsync(
            string email,
            string fullName,
            string otpCode,
            int expiresInMinutes = 5,
            string? purpose = null,
            string? traceId = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            SentEmails.Add((email, fullName, otpCode, expiresInMinutes));
            SentPurposes.Add(purpose);
            return Task.FromResult(true);
        }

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
            System.Threading.CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> SendAccountStatusChangedEmailAsync(
            string sourceEventId,
            Guid userId,
            string email,
            string fullName,
            bool isBanned,
            string? reason,
            DateTimeOffset changedAt,
            string? traceId = null,
            System.Threading.CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> SendPasswordChangedEmailAsync(
            string sourceEventId,
            Guid userId,
            string email,
            string fullName,
            PasswordChangeKind kind,
            DateTimeOffset changedAt,
            string? traceId = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            SentPasswordChanges.Add((sourceEventId, userId, email, fullName, kind, changedAt));
            return Task.FromResult(true);
        }
    }

    private sealed class TestFirebaseAuthService : IFirebaseAuthService
    {
        private readonly Func<string, FirebaseUserClaims> _handler;

        public TestFirebaseAuthService(Func<string, FirebaseUserClaims> handler)
        {
            _handler = handler;
        }

        public Task<FirebaseUserClaims> VerifyIdTokenAsync(string idToken, System.Threading.CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_handler(idToken));
        }
    }

    private sealed class MockJwksHttpMessageHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly string _jwksJson;
        public int RequestCount { get; private set; }

        public MockJwksHttpMessageHandler(string jwksJson)
        {
            _jwksJson = jwksJson;
        }

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            System.Threading.CancellationToken cancellationToken)
        {
            RequestCount++;
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(_jwksJson, System.Text.Encoding.UTF8, "application/json")
            };
            response.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
            {
                MaxAge = TimeSpan.FromMinutes(30)
            };
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task LoginWithGoogleAsync_creates_new_buyer_user_with_reputation_and_audit_log_and_returns_tokens()
    {
        using var dbContext = CreateInMemoryDbContext();
        dbContext.SystemConfigs.Add(new Domain.Entities.SystemConfig
        {
            ConfigKey = "DEFAULT_REPUTATION_SCORE",
            ConfigValue = "92",
            DataType = ConfigDataType.Int
        });
        await dbContext.SaveChangesAsync();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-001",
            Email: "GoogleBuyer@Nexus.Local",
            EmailVerified: true,
            DisplayName: "Google Buyer",
            GivenName: "Google",
            FamilyName: "Buyer",
            PictureUrl: "https://lh3.googleusercontent.com/avatar.png"));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var result = await authService.LoginWithGoogleAsync(new GoogleLoginDto(
            IdToken: "valid-firebase-token",
            DeviceInfo: "Chrome/Windows",
            IpAddress: "127.0.0.1"));

        Assert.False(string.IsNullOrWhiteSpace(result.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(result.RefreshToken));
        Assert.Equal("Bearer", result.TokenType);
        Assert.Equal("googlebuyer@nexus.local", result.Email);
        Assert.Equal("Google", result.User.FirstName);
        Assert.Equal("Buyer", result.User.LastName);
        Assert.Contains("buyer", result.Roles!);

        var savedUser = await dbContext.Users.FirstOrDefaultAsync(u => u.Email == "googlebuyer@nexus.local");
        Assert.NotNull(savedUser);
        Assert.Null(savedUser.PasswordHash);
        Assert.Equal("firebase-uid-001", savedUser.FirebaseUid);
        Assert.Equal(UserStatus.Active, savedUser.Status);
        Assert.NotNull(savedUser.EmailVerifiedAt);
        Assert.Equal("https://lh3.googleusercontent.com/avatar.png", savedUser.AvatarUrl);

        var reputation = await dbContext.ReputationScores.FirstOrDefaultAsync(r => r.UserId == savedUser.Id);
        Assert.NotNull(reputation);
        Assert.Equal(92, reputation.CurrentScore);
        Assert.Equal(TrustLevel.Excellent, reputation.TrustLevel);

        var auditLog = await dbContext.AuditLogs.FirstOrDefaultAsync(a => a.EntityId == savedUser.Id.ToString());
        Assert.NotNull(auditLog);
        Assert.Equal(AuditAction.UserCreate, auditLog.Action);

        var refreshToken = await dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.UserId == savedUser.Id);
        Assert.NotNull(refreshToken);
        Assert.False(refreshToken.IsRevoked);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_falls_back_to_email_local_part_when_names_are_missing()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-002",
            Email: "noname.buyer@nexus.local",
            EmailVerified: true,
            DisplayName: null,
            GivenName: null,
            FamilyName: null,
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var result = await authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token"));

        Assert.Equal("noname.buyer", result.User.FirstName);
        Assert.Equal("User", result.User.LastName);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_links_firebase_uid_for_existing_active_user()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        var existingUser = new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "existing@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"),
            FirstName = "Existing",
            LastName = "User",
            Status = UserStatus.Active,
            EmailVerifiedAt = DateTimeOffset.UtcNow.AddDays(-5)
        };
        dbContext.Users.Add(existingUser);
        await dbContext.SaveChangesAsync();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-linked",
            Email: "existing@nexus.local",
            EmailVerified: true,
            DisplayName: "Existing User",
            GivenName: "Existing",
            FamilyName: "User",
            PictureUrl: "https://example.com/pic.jpg"));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var result = await authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token"));

        Assert.Equal(existingUser.Id.ToString(), result.UserId);
        var updatedUser = await dbContext.Users.FirstAsync(u => u.Id == existingUser.Id);
        Assert.Equal("firebase-uid-linked", updatedUser.FirebaseUid);
        Assert.Equal("https://example.com/pic.jpg", updatedUser.AvatarUrl);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_activates_pending_verification_user_and_links_firebase_uid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        var pendingUser = new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "pending@nexus.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"),
            FirstName = "Pending",
            LastName = "User",
            Status = UserStatus.PendingVerification
        };
        dbContext.Users.Add(pendingUser);
        await dbContext.SaveChangesAsync();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-pending",
            Email: "pending@nexus.local",
            EmailVerified: true,
            DisplayName: "Pending User",
            GivenName: "Pending",
            FamilyName: "User",
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var result = await authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token"));

        Assert.Equal(pendingUser.Id.ToString(), result.UserId);
        var updatedUser = await dbContext.Users.FirstAsync(u => u.Id == pendingUser.Id);
        Assert.Equal(UserStatus.Active, updatedUser.Status);
        Assert.NotNull(updatedUser.EmailVerifiedAt);
        Assert.Equal("firebase-uid-pending", updatedUser.FirebaseUid);
        Assert.Null(updatedUser.PasswordHash);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_propagates_invalid_operation_exception_when_firebase_not_configured()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();
        var firebaseService = new TestFirebaseAuthService(_ =>
            throw new InvalidOperationException("Firebase ProjectId is not configured."));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token")));
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_conflict_when_email_is_linked_to_different_firebase_uid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        dbContext.Users.Add(new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "conflict@nexus.local",
            FirebaseUid = "firebase-uid-original",
            FirstName = "Conflict",
            LastName = "User",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-other",
            Email: "conflict@nexus.local",
            EmailVerified: true,
            DisplayName: null,
            GivenName: null,
            FamilyName: null,
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token")));

        Assert.Equal("FIREBASE_UID_MISMATCH", ex.ErrorCode);
        Assert.Equal(409, ex.StatusCode);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_forbidden_when_user_is_banned()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        dbContext.Users.Add(new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "banned.google@nexus.local",
            FirebaseUid = "firebase-uid-banned",
            FirstName = "Banned",
            LastName = "User",
            Status = UserStatus.Banned,
            BanReason = "Policy violation"
        });
        await dbContext.SaveChangesAsync();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-banned",
            Email: "banned.google@nexus.local",
            EmailVerified: true,
            DisplayName: null,
            GivenName: null,
            FamilyName: null,
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token")));

        Assert.Equal("ACCOUNT_BANNED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_not_found_when_user_is_deleted()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        dbContext.Users.Add(new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "deleted.google@nexus.local",
            FirebaseUid = "firebase-uid-deleted",
            FirstName = "Deleted",
            LastName = "User",
            Status = UserStatus.Deleted,
            IsDeleted = true
        });
        await dbContext.SaveChangesAsync();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-deleted",
            Email: "deleted.google@nexus.local",
            EmailVerified: true,
            DisplayName: null,
            GivenName: null,
            FamilyName: null,
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token")));

        Assert.Equal("USER_NOT_FOUND", ex.ErrorCode);
        Assert.Equal(404, ex.StatusCode);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_unauthorized_when_firebase_token_is_invalid()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        var firebaseService = new TestFirebaseAuthService(_ =>
            throw new Microsoft.IdentityModel.Tokens.SecurityTokenException("Invalid signature"));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("bad-token")));

        Assert.Equal("INVALID_FIREBASE_TOKEN", ex.ErrorCode);
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_forbidden_when_email_is_not_verified()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        var firebaseService = new TestFirebaseAuthService(_ => new FirebaseUserClaims(
            Uid: "firebase-uid-unverified",
            Email: "unverified@nexus.local",
            EmailVerified: false,
            DisplayName: "Unverified",
            GivenName: "Unverified",
            FamilyName: "User",
            PictureUrl: null));

        var authService = new AuthService(
            dbContext,
            otpService,
            NullLogger<AuthService>.Instance,
            jwtGenerator,
            null,
            firebaseService);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("valid-token")));

        Assert.Equal("FIREBASE_EMAIL_NOT_VERIFIED", ex.ErrorCode);
        Assert.Equal(403, ex.StatusCode);
    }

    [Fact]
    public async Task LoginWithGoogleAsync_throws_bad_request_when_id_token_is_empty()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            authService.LoginWithGoogleAsync(new GoogleLoginDto("   ")));

        Assert.Equal("VAL_INVALID_INPUT", ex.ErrorCode);
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_returns_invalid_credentials_when_user_has_null_password_hash()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var jwtGenerator = new TestJwtTokenGenerator();

        dbContext.Users.Add(new User.Domain.Entities.User
        {
            Id = Guid.NewGuid(),
            Email = "googleonly@nexus.local",
            PasswordHash = null,
            FirebaseUid = "firebase-uid-only",
            FirstName = "Google",
            LastName = "Only",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance, jwtGenerator);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.LoginAsync(new LoginDto("googleonly@nexus.local", "AnyPassword123!")));

        Assert.Equal("INVALID_CREDENTIALS", ex.ErrorCode);
        Assert.Equal(401, ex.StatusCode);
    }

    [Fact]
    public async Task ChangePasswordAsync_throws_password_not_set_when_user_has_null_password_hash()
    {
        using var dbContext = CreateInMemoryDbContext();
        var otpService = new TestRedisOtpService();
        var userId = Guid.NewGuid();

        dbContext.Users.Add(new User.Domain.Entities.User
        {
            Id = userId,
            Email = "googleonly.pwd@nexus.local",
            PasswordHash = null,
            FirebaseUid = "firebase-uid-only-pwd",
            FirstName = "Google",
            LastName = "Only",
            Status = UserStatus.Active
        });
        await dbContext.SaveChangesAsync();

        var authService = new AuthService(dbContext, otpService, NullLogger<AuthService>.Instance);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            authService.ChangePasswordAsync(userId, new ChangePasswordDto("OldPass123!", "NewPass123!", "NewPass123!")));

        Assert.Equal("PASSWORD_NOT_SET", ex.ErrorCode);
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task FirebaseAuthService_verifies_valid_rs256_jwt_against_jwks_and_caches_keys()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var rsaKey = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa) { KeyId = "test-key-1" };
        var jwk = Microsoft.IdentityModel.Tokens.JsonWebKeyConverter.ConvertFromRSASecurityKey(rsaKey);
        var jwksJson = System.Text.Json.JsonSerializer.Serialize(new { keys = new[] { jwk } });

        var handler = new MockJwksHttpMessageHandler(jwksJson);
        using var httpClient = new System.Net.Http.HttpClient(handler);
        using var memoryCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(
            new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["Firebase:ProjectId"] = "nexus-test-project"
            })
            .Build();

        var service = new User.Infrastructure.Services.Auth.FirebaseAuthService(
            httpClient,
            memoryCache,
            config,
            NullLogger<User.Infrastructure.Services.Auth.FirebaseAuthService>.Instance);

        var now = DateTime.UtcNow;
        var tokenDescriptor = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: "https://securetoken.google.com/nexus-test-project",
            audience: "nexus-test-project",
            claims: new[]
            {
                new System.Security.Claims.Claim("sub", "uid-rsa-123"),
                new System.Security.Claims.Claim("user_id", "uid-rsa-123"),
                new System.Security.Claims.Claim("email", "rsa.user@gmail.com"),
                new System.Security.Claims.Claim("email_verified", "true"),
                new System.Security.Claims.Claim("name", "RSA User"),
                new System.Security.Claims.Claim("given_name", "RSA"),
                new System.Security.Claims.Claim("family_name", "User"),
                new System.Security.Claims.Claim("picture", "https://example.com/rsa.png")
            },
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(
                rsaKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));

        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(tokenDescriptor);

        var claims1 = await service.VerifyIdTokenAsync(jwt);
        var claims2 = await service.VerifyIdTokenAsync(jwt);

        Assert.Equal("uid-rsa-123", claims1.Uid);
        Assert.Equal("rsa.user@gmail.com", claims1.Email);
        Assert.True(claims1.EmailVerified);
        Assert.Equal("RSA", claims1.GivenName);
        Assert.Equal("User", claims1.FamilyName);
        Assert.Equal("https://example.com/rsa.png", claims1.PictureUrl);
        Assert.Equal(claims1.Uid, claims2.Uid);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task FirebaseAuthService_rejects_wrong_audience_token()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var rsaKey = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa) { KeyId = "test-key-2" };
        var jwk = Microsoft.IdentityModel.Tokens.JsonWebKeyConverter.ConvertFromRSASecurityKey(rsaKey);
        var jwksJson = System.Text.Json.JsonSerializer.Serialize(new { keys = new[] { jwk } });

        var handler = new MockJwksHttpMessageHandler(jwksJson);
        using var httpClient = new System.Net.Http.HttpClient(handler);
        using var memoryCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(
            new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["Firebase:ProjectId"] = "nexus-test-project"
            })
            .Build();

        var service = new User.Infrastructure.Services.Auth.FirebaseAuthService(
            httpClient,
            memoryCache,
            config,
            NullLogger<User.Infrastructure.Services.Auth.FirebaseAuthService>.Instance);

        var now = DateTime.UtcNow;
        var tokenDescriptor = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: "https://securetoken.google.com/nexus-test-project",
            audience: "wrong-project",
            claims: new[]
            {
                new System.Security.Claims.Claim("sub", "uid-rsa-123"),
                new System.Security.Claims.Claim("email", "rsa.user@gmail.com")
            },
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(
                rsaKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));

        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(tokenDescriptor);

        await Assert.ThrowsAnyAsync<Microsoft.IdentityModel.Tokens.SecurityTokenException>(() =>
            service.VerifyIdTokenAsync(jwt));
    }

    [Fact]
    public async Task FirebaseAuthService_refreshes_jwks_on_signature_failure_and_verifies_rotated_key()
    {
        using var rsaOld = System.Security.Cryptography.RSA.Create(2048);
        var oldKey = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsaOld) { KeyId = "old-key" };
        var oldJwk = Microsoft.IdentityModel.Tokens.JsonWebKeyConverter.ConvertFromRSASecurityKey(oldKey);
        var oldJwksJson = System.Text.Json.JsonSerializer.Serialize(new { keys = new[] { oldJwk } });

        using var rsaNew = System.Security.Cryptography.RSA.Create(2048);
        var newKey = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsaNew) { KeyId = "new-key" };
        var newJwk = Microsoft.IdentityModel.Tokens.JsonWebKeyConverter.ConvertFromRSASecurityKey(newKey);
        var newJwksJson = System.Text.Json.JsonSerializer.Serialize(new { keys = new[] { newJwk } });

        var callCount = 0;
        var rotatingHandler = new RotatingJwksHttpMessageHandler(() =>
        {
            callCount++;
            return callCount == 1 ? oldJwksJson : newJwksJson;
        });

        using var httpClient = new System.Net.Http.HttpClient(rotatingHandler);
        using var memoryCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(
            new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["Firebase:ProjectId"] = "nexus-test-project"
            })
            .Build();

        var service = new User.Infrastructure.Services.Auth.FirebaseAuthService(
            httpClient,
            memoryCache,
            config,
            NullLogger<User.Infrastructure.Services.Auth.FirebaseAuthService>.Instance);

        var now = DateTime.UtcNow;
        var oldToken = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: "https://securetoken.google.com/nexus-test-project",
            audience: "nexus-test-project",
            claims: new[]
            {
                new System.Security.Claims.Claim("sub", "uid-old"),
                new System.Security.Claims.Claim("email", "old@gmail.com"),
                new System.Security.Claims.Claim("email_verified", "true")
            },
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(
                oldKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));

        var newToken = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: "https://securetoken.google.com/nexus-test-project",
            audience: "nexus-test-project",
            claims: new[]
            {
                new System.Security.Claims.Claim("sub", "uid-rotated"),
                new System.Security.Claims.Claim("email", "rotated@gmail.com"),
                new System.Security.Claims.Claim("email_verified", "true")
            },
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(
                newKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));

        var jwtHandler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var oldClaims = await service.VerifyIdTokenAsync(jwtHandler.WriteToken(oldToken));
        Assert.Equal("uid-old", oldClaims.Uid);
        Assert.Equal(1, callCount);

        var rotatedClaims = await service.VerifyIdTokenAsync(jwtHandler.WriteToken(newToken));
        Assert.Equal("uid-rotated", rotatedClaims.Uid);
        Assert.Equal(2, callCount);
    }

    private sealed class RotatingJwksHttpMessageHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly Func<string> _jwksProvider;

        public RotatingJwksHttpMessageHandler(Func<string> jwksProvider)
        {
            _jwksProvider = jwksProvider;
        }

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            System.Threading.CancellationToken cancellationToken)
        {
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(_jwksProvider(), System.Text.Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
