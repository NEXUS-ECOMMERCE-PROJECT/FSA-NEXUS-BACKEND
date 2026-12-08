using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using User.Infrastructure.Persistence;

#nullable disable

namespace User.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Adds storefront showcase configuration JSON and update timestamp columns to SellerProfiles.
    /// Idempotent because shared databases may apply additive schema changes out-of-band.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261201001500_AddSellerShowcaseConfig")]
    public partial class AddSellerShowcaseConfig : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""SellerProfiles"" ADD COLUMN IF NOT EXISTS ""ShowcaseConfigJson"" jsonb NULL;
ALTER TABLE ""SellerProfiles"" ADD COLUMN IF NOT EXISTS ""ShowcaseUpdatedAt"" timestamp with time zone NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""SellerProfiles"" DROP COLUMN IF EXISTS ""ShowcaseUpdatedAt"";
ALTER TABLE ""SellerProfiles"" DROP COLUMN IF EXISTS ""ShowcaseConfigJson"";");
        }
    }
}
