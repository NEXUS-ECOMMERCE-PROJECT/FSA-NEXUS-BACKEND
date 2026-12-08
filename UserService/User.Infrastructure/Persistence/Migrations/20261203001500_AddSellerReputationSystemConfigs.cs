using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using User.Infrastructure.Persistence;

#nullable disable

namespace User.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Seeds dynamic seller reputation configuration keys in SystemConfigs.
    /// Idempotent so existing admin-configured values are preserved.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261203001500_AddSellerReputationSystemConfigs")]
    public partial class AddSellerReputationSystemConfigs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
INSERT INTO ""SystemConfigs"" (""Id"", ""ConfigKey"", ""ConfigValue"", ""DataType"", ""Description"", ""MinValue"", ""MaxValue"", ""CreatedAt"", ""UpdatedAt"", ""IsDeleted"")
SELECT v.""Id"", v.""ConfigKey"", v.""ConfigValue"", v.""DataType"", v.""Description"", v.""MinValue"", v.""MaxValue"", v.""CreatedAt"", v.""UpdatedAt"", false
FROM (VALUES
    ('11111111-2222-3333-4444-555555555561'::uuid, 'SELLER_MIN_REPUTATION_REGISTER', '50', 1, 'Minimum buyer reputation score required to register and be approved as a seller.', 0::numeric, 100::numeric, '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz),
    ('11111111-2222-3333-4444-555555555562'::uuid, 'DEFAULT_SELLER_REPUTATION_SCORE', '50', 1, 'Initial seller reputation score assigned when a seller registration is approved.', 0::numeric, 100::numeric, '2026-01-01T00:00:00Z'::timestamptz, '2026-01-01T00:00:00Z'::timestamptz)
) AS v(""Id"", ""ConfigKey"", ""ConfigValue"", ""DataType"", ""Description"", ""MinValue"", ""MaxValue"", ""CreatedAt"", ""UpdatedAt"")
WHERE NOT EXISTS (
    SELECT 1 FROM ""SystemConfigs"" sc WHERE sc.""ConfigKey"" = v.""ConfigKey"" OR sc.""Id"" = v.""Id""
);

UPDATE ""SystemConfigs""
SET ""IsDeleted"" = false, ""DeletedAt"" = NULL
WHERE ""ConfigKey"" IN (
    'SELLER_MIN_REPUTATION_REGISTER',
    'DEFAULT_SELLER_REPUTATION_SCORE'
) AND ""IsDeleted"" = true;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
