namespace Commerce.UnitTests.Application;

using System;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Commerce.Application;
using Commerce.Application.Interfaces;
using Commerce.Application.Services.OrderShippingExpenses;
using Commerce.Domain.Entities;
using Commerce.Domain.Enums;
using Commerce.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

public sealed class OrderShippingExpensesTests
{
    [PostgresFact]
    public async Task ReportsCodAndLegacyOnceAndBucketsByVietnamDate()
    {
        var adminConnection = Environment.GetEnvironmentVariable("COMMERCE_TEST_DB");
        var options = new NpgsqlConnectionStringBuilder(adminConnection) { Database = $"finance_{Guid.NewGuid():N}" };
        await using (var admin = new NpgsqlConnection(adminConnection))
        {
            await admin.OpenAsync();
            await new NpgsqlCommand($"CREATE DATABASE \"{options.Database}\"", admin).ExecuteNonQueryAsync();
        }
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(builder => builder.UseNpgsql(options.ConnectionString));
        services.AddScoped<ICommerceDbContext>(provider => provider.GetRequiredService<AppDbContext>());
        services.AddApplicationServices();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        try
        {
            foreach (var statement in Regex.Split(db.Database.GenerateCreateScript(), @";\s*\r?\n"))
            {
                var sql = statement.Trim();
                if (sql.Length > 0 && !sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase))
                    await db.Database.ExecuteSqlRawAsync(sql);
            }
            var time = new DateTimeOffset(2026, 10, 31, 18, 30, 0, TimeSpan.Zero);
            var order = new Order
            {
                Id = Guid.NewGuid(), BuyerId = Guid.NewGuid(), Status = OrderStatus.Completed,
                PaymentDeadlineAt = time, TotalAmount = 20000m
            };
            db.Orders.Add(order);
            db.SubOrders.AddRange(
                SubOrder("COD", PaymentMethod.Cod, 2, true, 2000m),
                SubOrder("LEGACY", PaymentMethod.Wallet, 1, true, 3000m),
                SubOrder("V2", PaymentMethod.Stripe, 2, true, 5000m),
                SubOrder("PENDING", PaymentMethod.Wallet, 1, false, 7000m));
            var heldAuction = Auction("HELD-AUCTION", SubOrderStatus.Paid);
            var settledAuction = Auction("SETTLED-AUCTION", SubOrderStatus.Completed);
            var unpaidAuction = Auction("UNPAID-AUCTION", SubOrderStatus.PendingPayment);
            db.AuctionOrders.AddRange(heldAuction, settledAuction, unpaidAuction);
            db.SettlementSnapshots.Add(new SettlementSnapshot
            {
                Id = Guid.NewGuid(), BusinessType = "AuctionPayout", OrderId = settledAuction.Id,
                SubOrderId = settledAuction.Id, SellerId = settledAuction.SellerId,
                SellerReceiveAmount = 9000m, PlatformFeeAmount = 1000m, ShippingAmount = 500m,
                SubsidyAmount = 0m, OrderEscrowAmount = 8500m, DepositEscrowAmount = 2000m,
                Status = SettlementSnapshotStatus.Completed,
            });
            await db.SaveChangesAsync();

            var service = scope.ServiceProvider.GetRequiredService<IOrderShippingExpensesService>();
            var report = await service.GetAsync(new(time.AddHours(-1), time.AddHours(1), "month", PageSize: 1), default);
            Assert.Equal(5000m, report.Total);
            Assert.Equal(2000m, report.CodTotal);
            Assert.Equal(16_000m, report.HeldForSellers);
            Assert.Equal(7500m, report.HeldShipping);
            Assert.Equal(1000m, report.HeldPlatformFees);
            Assert.Equal(new DateOnly(2026, 11, 1), Assert.Single(report.Points).Period);
            Assert.Equal(2, report.Entries.Pagination.TotalCount);
            Assert.Single(report.Entries.Items);

            AuctionOrder Auction(string number, SubOrderStatus status) => new()
            {
                Id = Guid.NewGuid(), AuctionId = Guid.NewGuid(), OrderNo = number,
                BuyerId = order.BuyerId, SellerId = Guid.NewGuid(), ProductId = Guid.NewGuid(),
                ProductNameSnapshot = "Auction item", WinningAmount = 10_000m, DepositAmount = 2000m,
                Status = status, PaymentMethod = PaymentMethod.Wallet, SettlementProtocolVersion = 2,
                PaidAt = status == SubOrderStatus.PendingPayment ? null : time,
                PaymentDeadlineAt = time, ShippingFeeAmount = 500m, TotalAmount = 8500m,
                SellerReceiveAmount = 9000m, PlatformFeeAmount = 1000m
            };

            SubOrder SubOrder(string name, PaymentMethod method, int version, bool settled, decimal fee) => new()
            {
                Id = Guid.NewGuid(), SubOrderNo = name, OrderId = order.Id, BuyerId = order.BuyerId, SellerId = Guid.NewGuid(),
                Status = SubOrderStatus.Completed, PaymentMethod = method, SettlementProtocolVersion = version,
                ContactPhone = "", ShippingFeeAmount = fee, SellerReceiveAmount = fee, PaymentDeadlineAt = time,
                CompletedAt = time, IsEscrowSettled = settled
            };
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
