using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using User.Infrastructure.Persistence;

#nullable disable

namespace User.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Ensures all default reputation and platform system configs exist and are not soft-deleted.
    /// Idempotent so existing configured values are preserved.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261201144500_EnsureReputationSystemConfigsSeeded")]
    public partial class EnsureReputationSystemConfigsSeeded : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
INSERT INTO ""SystemConfigs"" (""Id"", ""ConfigKey"", ""ConfigValue"", ""DataType"", ""Description"", ""CreatedAt"", ""UpdatedAt"", ""IsDeleted"")
SELECT v.""Id"", v.""ConfigKey"", v.""ConfigValue"", v.""DataType"", v.""Description"", v.""CreatedAt"", v.""UpdatedAt"", false
FROM (VALUES
    ('11111111-2222-3333-4444-555555555551'::uuid, 'DEFAULT_REPUTATION_SCORE', '50', 1, 'Điểm uy tín mặc định khi đăng ký mới', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555552'::uuid, 'AUTO_APPROVE_BUYER', 'true', 3, 'Tự động kích hoạt tài khoản buyer sau xác thực email', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555553'::uuid, 'AUCTION_MIN_REPUTATION_BID', '40', 1, 'Minimum buyer reputation score required to place a bid in an auction.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555554'::uuid, 'AUCTION_MIN_REPUTATION_CREATE', '50', 1, 'Minimum seller reputation score required to create and open an auction.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555555'::uuid, 'FEATURE_REPUTATION_ENFORCEMENT', 'true', 3, 'Toggle strict reputation score enforcement across auctions and commerce.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555556'::uuid, 'PAYMENT_TIMEOUT_PENALTY_SCORE', '10', 1, 'Reputation score points deducted when a buyer defaults on auction payment.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555557'::uuid, 'SELLER_CANCEL_PENALTY_SCORE', '5', 1, 'Reputation score points deducted when a seller cancels an order or auction.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555558'::uuid, 'ANTI_FARMING_COOLDOWN_DAYS', '7', 1, 'Minimum days between positive reputation rewards for the same trading pair.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555559'::uuid, 'ORDER_COMPLETED_REWARD_SCORE', '1', 1, 'Reputation score points rewarded upon completing an order.', '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz)
) AS v(""Id"", ""ConfigKey"", ""ConfigValue"", ""DataType"", ""Description"", ""CreatedAt"", ""UpdatedAt"")
WHERE NOT EXISTS (
    SELECT 1 FROM ""SystemConfigs"" sc WHERE sc.""ConfigKey"" = v.""ConfigKey"" OR sc.""Id"" = v.""Id""
);

UPDATE ""SystemConfigs""
SET ""IsDeleted"" = false, ""DeletedAt"" = NULL
WHERE ""ConfigKey"" IN (
    'DEFAULT_REPUTATION_SCORE',
    'AUTO_APPROVE_BUYER',
    'AUCTION_MIN_REPUTATION_BID',
    'AUCTION_MIN_REPUTATION_CREATE',
    'FEATURE_REPUTATION_ENFORCEMENT',
    'PAYMENT_TIMEOUT_PENALTY_SCORE',
    'SELLER_CANCEL_PENALTY_SCORE',
    'ANTI_FARMING_COOLDOWN_DAYS',
    'ORDER_COMPLETED_REWARD_SCORE'
) AND ""IsDeleted"" = true;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
