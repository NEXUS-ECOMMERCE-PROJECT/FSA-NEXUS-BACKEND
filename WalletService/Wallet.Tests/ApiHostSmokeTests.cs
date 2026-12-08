namespace Wallet.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Interfaces;
using Wallet.Domain.Entities;
using Wallet.Domain.Enums;
using Wallet.Infrastructure.Persistence;
using Xunit;

public sealed class ApiHostSmokeTests
{
    [Fact]
    public async Task HealthEndpoint_Returns200Healthy()
    {
        await using var factory = new WalletApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("wallet-service", document.RootElement.GetProperty("service").GetString());
    }

    [Fact]
    public async Task SwaggerJson_Returns200ValidOpenApiDocument()
    {
        await using var factory = new WalletApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var openApiVersion = root.GetProperty("openapi").GetString();
        Assert.NotNull(openApiVersion);
        Assert.StartsWith("3.", openApiVersion, StringComparison.Ordinal);

        var paths = root.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/wallets/me", out _));
        Assert.True(paths.TryGetProperty("/api/v1/wallets/transactions", out _));
        Assert.True(paths.TryGetProperty("/api/v1/admin/wallets/ledger", out _));
        Assert.True(paths.TryGetProperty("/api/v1/admin/wallets/reconciliation", out _));

        foreach (var path in paths.EnumerateObject())
        {
            Assert.DoesNotContain("/internal/", path.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task UserAndAdminReadEndpoints_BindQueryRecordsAndHeadersThroughMvcPipeline()
    {
        await using var factory = new WalletApiFactory();
        using var client = factory.CreateClient();
        var buyerId = Guid.NewGuid().ToString("D");
        var adminId = Guid.NewGuid().ToString("D");

        using (var walletReq = NewRequest(HttpMethod.Get, "/api/v1/wallets/me", buyerId, "buyer"))
        using (var walletRes = await client.SendAsync(walletReq))
        {
            Assert.Equal(HttpStatusCode.OK, walletRes.StatusCode);
            using var walletJson = JsonDocument.Parse(await walletRes.Content.ReadAsStringAsync());
            Assert.Equal(buyerId, walletJson.RootElement.GetProperty("userId").GetString());
            Assert.Equal("Active", walletJson.RootElement.GetProperty("status").GetString());
        }

        using (var txReq = NewRequest(HttpMethod.Get, "/api/v1/wallets/transactions?page=1&pageSize=10&type=ALL", buyerId, "buyer"))
        using (var txRes = await client.SendAsync(txReq))
        {
            Assert.Equal(HttpStatusCode.OK, txRes.StatusCode);
            using var txJson = JsonDocument.Parse(await txRes.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Array, txJson.RootElement.GetProperty("items").ValueKind);
            Assert.Equal(1, txJson.RootElement.GetProperty("pagination").GetProperty("pageIndex").GetInt32());
        }

        using (var ledgerReq = NewRequest(HttpMethod.Get, "/api/v1/admin/wallets/ledger?page=1&pageSize=10", adminId, "admin"))
        using (var ledgerRes = await client.SendAsync(ledgerReq))
        {
            Assert.Equal(HttpStatusCode.OK, ledgerRes.StatusCode);
            using var ledgerJson = JsonDocument.Parse(await ledgerRes.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Array, ledgerJson.RootElement.GetProperty("items").ValueKind);
        }

        using (var reconReq = NewRequest(HttpMethod.Get, "/api/v1/admin/wallets/reconciliation?page=1&pageSize=10", adminId, "admin"))
        using (var reconRes = await client.SendAsync(reconReq))
        {
            Assert.Equal(HttpStatusCode.OK, reconRes.StatusCode);
            using var reconJson = JsonDocument.Parse(await reconRes.Content.ReadAsStringAsync());
            Assert.Equal(1, reconJson.RootElement.GetProperty("pagination").GetProperty("totalCount").GetInt32());
        }

        using (var invalidPageReq = NewRequest(HttpMethod.Get, "/api/v1/admin/wallets/ledger?page=0", adminId, "admin"))
        using (var invalidPageRes = await client.SendAsync(invalidPageReq))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidPageRes.StatusCode);
            using var errorJson = JsonDocument.Parse(await invalidPageRes.Content.ReadAsStringAsync());
            Assert.Equal("VAL_INVALID_INPUT", errorJson.RootElement.GetProperty("errorCode").GetString());
        }

        using (var staffReconReq = NewRequest(HttpMethod.Get, "/api/v1/admin/wallets/reconciliation?page=1&pageSize=10", adminId, "staff"))
        using (var staffReconRes = await client.SendAsync(staffReconReq))
        {
            Assert.Equal(HttpStatusCode.Forbidden, staffReconRes.StatusCode);
        }
    }

    [Fact]
    public async Task SellerAndStaff_ProcessWithdrawalWithSavedRecipientAndOneWalletDebit()
    {
        await using var factory = new WalletApiFactory();
        using var client = factory.CreateClient();
        var sellerId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
            database.Wallets.Add(new WalletAccount
            {
                UserId = sellerId, Balance = 150_000m, LockedBalance = 50_000m, Currency = CurrencyCode.Vnd
            });
            await database.SaveChangesAsync();
        }

        const string accounts = "/api/v1/wallets/bank-accounts";
        const string withdrawals = "/api/v1/wallets/withdrawals";
        const string staffWithdrawals = "/api/v1/admin/wallets/withdrawals";
        using var bank = await Send(HttpMethod.Post, accounts, sellerId, "seller", HttpStatusCode.Created,
            new { bankName = "VCB", accountNumber = "12345678", accountHolderName = "Original Seller" });
        var bankId = bank.RootElement.GetProperty("id").GetGuid();
        Assert.True(bank.RootElement.GetProperty("isDefault").GetBoolean());

        var submit = new { amount = 100_000, bankAccountId = bankId };
        using var created = await Send(HttpMethod.Post, withdrawals, sellerId, "seller", HttpStatusCode.Created,
            submit, idempotencyKey: "wallet-smoke-withdrawal");
        var id = created.RootElement.GetProperty("withdrawalId").GetGuid();
        Assert.Equal("Pending", created.RootElement.GetProperty("status").GetString());

        var updatedBank = new { bankName = "ACB", accountNumber = "98765432", accountHolderName = "New Recipient" };
        using var foreignEdit = await Send(HttpMethod.Patch, $"{accounts}/{bankId}", Guid.NewGuid(), "seller",
            HttpStatusCode.NotFound, updatedBank);
        using var edited = await Send(HttpMethod.Patch, $"{accounts}/{bankId}", sellerId, "seller",
            HttpStatusCode.OK, updatedBank);
        Assert.True(edited.RootElement.GetProperty("isDefault").GetBoolean());

        using var replay = await Send(HttpMethod.Post, withdrawals, sellerId, "seller", HttpStatusCode.OK,
            submit, idempotencyKey: "wallet-smoke-withdrawal");
        Assert.Equal(id, replay.RootElement.GetProperty("withdrawalId").GetGuid());
        using var conflictingReplay = await Send(HttpMethod.Post, withdrawals, sellerId, "seller", HttpStatusCode.Conflict,
            new { amount = 100_000 }, idempotencyKey: "wallet-smoke-withdrawal");
        Assert.Equal("IDEMPOTENCY_KEY_REUSED", conflictingReplay.RootElement.GetProperty("errorCode").GetString());

        using var pending = await Send(HttpMethod.Get, $"{staffWithdrawals}?status=Pending", staffId, "staff",
            HttpStatusCode.OK);
        var entry = Assert.Single(pending.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("Original Seller", entry.GetProperty("bankAccountHolder").GetString());
        Assert.Equal("12345678", entry.GetProperty("bankAccountNumber").GetString());

        var actionPath = $"{staffWithdrawals}/{id}";
        using var rejectedWithoutReason = await Send(HttpMethod.Patch, actionPath, staffId, "staff",
            HttpStatusCode.BadRequest, new { action = "Reject" });
        using var approved = await Send(HttpMethod.Patch, actionPath, staffId, "staff", HttpStatusCode.OK,
            new { action = "Approve" });
        Assert.Equal("Approved", approved.RootElement.GetProperty("status").GetString());
        using var cancelledTooLate = await Send(HttpMethod.Post, $"{withdrawals}/{id}/cancel", sellerId, "seller",
            HttpStatusCode.Conflict);
        using var processing = await Send(HttpMethod.Patch, actionPath, staffId, "staff", HttpStatusCode.OK,
            new { action = "StartProcessing" });
        using var completed = await Send(HttpMethod.Patch, actionPath, staffId, "staff", HttpStatusCode.OK,
            new { action = "Complete", transferConfirmed = true, transferReference = "BANK-SMOKE-1" });

        using (var delete = NewRequest(HttpMethod.Delete, $"{accounts}/{bankId}", sellerId.ToString(), "seller"))
        using (var deleted = await client.SendAsync(delete))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        using var replayAfterDelete = await Send(HttpMethod.Post, withdrawals, sellerId, "seller", HttpStatusCode.OK,
            submit, idempotencyKey: "wallet-smoke-withdrawal");
        Assert.Equal(id, replayAfterDelete.RootElement.GetProperty("withdrawalId").GetGuid());

        using var mine = await Send(HttpMethod.Get, $"{withdrawals}?status=Completed&oldestFirst=true", sellerId, "seller",
            HttpStatusCode.OK);
        var summary = Assert.Single(mine.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("Completed", summary.GetProperty("status").GetString());
        Assert.Equal("****5678", summary.GetProperty("maskedAccountNumber").GetString());
        Assert.NotEqual(default, summary.GetProperty("createdAt").GetDateTimeOffset());
        Assert.NotEqual(default, summary.GetProperty("processedAt").GetDateTimeOffset());
        Assert.NotEqual(default, summary.GetProperty("completedAt").GetDateTimeOffset());

        using var verifyScope = factory.Services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var wallet = await verify.Wallets.SingleAsync(item => item.UserId == sellerId);
        Assert.Equal(50_000m, wallet.Balance);
        Assert.Equal(50_000m, wallet.LockedBalance);
        var transaction = Assert.Single(await verify.WalletTransactions.Where(item => item.ReferenceId == id).ToListAsync());
        Assert.Equal(WalletTransactionType.WithdrawalDebit, transaction.Type);

        async Task<JsonDocument> Send(HttpMethod method, string path, Guid userId, string role,
            HttpStatusCode expectedStatus, object? body = null, string? idempotencyKey = null)
        {
            using var request = NewRequest(method, path, userId.ToString(), role);
            if (body is not null) request.Content = JsonContent.Create(body);
            if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
            using var response = await client.SendAsync(request);
            Assert.Equal(expectedStatus, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string uri, string userId, string roles)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("x-user-id", userId);
        request.Headers.Add("x-user-roles", roles);
        return request;
    }

    private sealed class WalletApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = $"wallet-smoke-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Port=5440;Database=wallet_smoke_unused;Username=postgres;Password=unused");
            builder.UseSetting("Swagger:Enabled", "true");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Swagger:Enabled"] = "true",
                    ["ReleaseFeatures:WithdrawalsEnabled"] = "true",
                    ["Stripe:SecretKey"] = "",
                    ["Stripe:WebhookSecret"] = "",
                    ["Stripe:SuccessUrl"] = "",
                    ["Stripe:CancelUrl"] = "",
                    ["Otel:Endpoint"] = "",
                    ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "",
                    ["ConnectionStrings:DefaultConnection"] =
                        "Host=localhost;Port=5440;Database=wallet_smoke_unused;Username=postgres;Password=unused"
                });
            });

            builder.ConfigureTestServices(services =>
            {
                var toRemove = services
                    .Where(descriptor =>
                        descriptor.ServiceType == typeof(DbContextOptions<WalletDbContext>) ||
                        descriptor.ServiceType == typeof(DbContextOptions) ||
                        descriptor.ServiceType == typeof(WalletDbContext) ||
                        descriptor.ServiceType == typeof(IWalletDbContext) ||
                        (descriptor.ServiceType.IsGenericType &&
                         descriptor.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal)))
                    .ToList();

                foreach (var descriptor in toRemove)
                {
                    services.Remove(descriptor);
                }

                services.AddDbContext<WalletDbContext>(options =>
                    options.UseInMemoryDatabase(_dbName)
                        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));

                services.AddScoped<IWalletDbContext>(sp =>
                    new InMemoryIWalletDbContextAdapter(sp.GetRequiredService<WalletDbContext>()));
            });
        }
    }

    private sealed class InMemoryIWalletDbContextAdapter(WalletDbContext inner) : IWalletDbContext
    {
        public DbSet<WalletAccount> Wallets => inner.Wallets;
        public DbSet<AuctionHold> AuctionHolds => inner.AuctionHolds;
        public DbSet<AuctionHoldOperation> AuctionHoldOperations => inner.AuctionHoldOperations;
        public DbSet<AuctionHoldCapture> AuctionHoldCaptures => inner.AuctionHoldCaptures;
        public DbSet<AuctionCaptureTransfer> AuctionCaptureTransfers => inner.AuctionCaptureTransfers;
        public DbSet<AuctionDepositEscrow> AuctionDepositEscrows => inner.AuctionDepositEscrows;
        public DbSet<OrderEscrow> OrderEscrows => inner.OrderEscrows;
        public DbSet<WalletTransaction> WalletTransactions => inner.WalletTransactions;
        public DbSet<BankAccount> BankAccounts => inner.BankAccounts;
        public DbSet<WalletTopup> WalletTopups => inner.WalletTopups;
        public DbSet<DirectPaymentOrder> DirectPaymentOrders => inner.DirectPaymentOrders;
        public DbSet<StripePaymentAttempt> StripePaymentAttempts => inner.StripePaymentAttempts;
        public DbSet<StripeWebhookEvent> StripeWebhookEvents => inner.StripeWebhookEvents;
        public DbSet<VnpayIpnLog> VnpayIpnLogs => inner.VnpayIpnLogs;
        public DbSet<WithdrawalRequest> WithdrawalRequests => inner.WithdrawalRequests;
        public DbSet<AuditLog> AuditLogs => inner.AuditLogs;
        public DbSet<LedgerSettings> LedgerSettings => inner.LedgerSettings;
        public DbSet<LedgerPostingPending> LedgerPostingPending => inner.LedgerPostingPending;
        public DbSet<LedgerAccount> LedgerAccounts => inner.LedgerAccounts;
        public DbSet<JournalEntry> JournalEntries => inner.JournalEntries;
        public DbSet<JournalLine> JournalLines => inner.JournalLines;
        public DbSet<ReconciliationRun> ReconciliationRuns => inner.ReconciliationRuns;
        public DbSet<ReconciliationFinding> ReconciliationFindings => inner.ReconciliationFindings;
        public DbSet<OrderSettlement> OrderSettlements => inner.OrderSettlements;
        public DbSet<PlatformSubsidyBudget> PlatformSubsidyBudgets => inner.PlatformSubsidyBudgets;
        public DbSet<PlatformSubsidyReservation> PlatformSubsidyReservations => inner.PlatformSubsidyReservations;
        public DbSet<RefundFundPayout> RefundFundPayouts => inner.RefundFundPayouts;
        public DatabaseFacade Database => inner.Database;

        public Task LockOrderPaymentAsync(Guid orderId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LockAuctionKeyAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<AuctionHold?> LockAuctionHoldAsync(Guid holdId, CancellationToken cancellationToken) =>
            inner.AuctionHolds.SingleOrDefaultAsync(hold => hold.Id == holdId, cancellationToken);

        public Task<WalletAccount?> LockWalletByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
            inner.Wallets.SingleOrDefaultAsync(w => w.UserId == userId, cancellationToken);

        public Task<WalletAccount?> LockWalletByIdAsync(Guid walletId, CancellationToken cancellationToken) =>
            inner.Wallets.SingleOrDefaultAsync(w => w.Id == walletId, cancellationToken);

        public Task<WalletTopup?> LockTopupByIdAsync(Guid topupId, CancellationToken cancellationToken) =>
            inner.WalletTopups.SingleOrDefaultAsync(t => t.Id == topupId, cancellationToken);

        public Task<DirectPaymentOrder?> LockDirectPaymentOrderByIdAsync(Guid orderId, CancellationToken cancellationToken) =>
            inner.DirectPaymentOrders.SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken);

        public Task<StripePaymentAttempt?> LockStripePaymentAttemptAsync(Guid attemptId, CancellationToken cancellationToken) =>
            inner.StripePaymentAttempts.SingleOrDefaultAsync(a => a.Id == attemptId, cancellationToken);

        public Task<WithdrawalRequest?> LockWithdrawalRequestAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
            inner.WithdrawalRequests.SingleOrDefaultAsync(r => r.Id == withdrawalId, cancellationToken);

        public Task<OrderEscrow?> LockOrderEscrowByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
            inner.OrderEscrows.SingleOrDefaultAsync(e => e.OrderId == orderId, cancellationToken);

        public async Task<IReadOnlyList<AuctionDepositEscrow>> LockDepositEscrowsByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
            (await inner.AuctionDepositEscrows.Where(e => e.OrderId == orderId).ToListAsync(cancellationToken))
                .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToList();

        public Task<AuctionDepositEscrow?> LockDepositEscrowByHoldIdAsync(Guid holdId, CancellationToken cancellationToken) =>
            inner.AuctionDepositEscrows.SingleOrDefaultAsync(e => e.HoldId == holdId, cancellationToken);

        public Task<PlatformSubsidyBudget?> LockSubsidyBudgetAsync(Guid budgetId, CancellationToken cancellationToken) =>
            inner.PlatformSubsidyBudgets.SingleOrDefaultAsync(b => b.Id == budgetId, cancellationToken);

        public void EnsureNoPendingChanges() => inner.EnsureNoPendingChanges();

        public Task ReloadUnmodifiedAsync<TEntity>(TEntity entity, CancellationToken cancellationToken) where TEntity : class =>
            inner.ReloadUnmodifiedAsync(entity, cancellationToken);

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            inner.SaveChangesAsync(cancellationToken);
    }
}
