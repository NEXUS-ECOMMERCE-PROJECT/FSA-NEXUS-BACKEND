using Fulfillment.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulfillment.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Seeds the isolated SIMULATOR carrier and aligns GHN priority idempotently.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261129100000_AddSimulatorCarrierSeed")]
    public partial class AddSimulatorCarrierSeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
INSERT INTO carriers (id, code, name, priority, is_active, created_at, updated_at, is_deleted)
SELECT 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee', 'SIMULATOR', 'Nexus Simulator Express', 10, TRUE, TIMESTAMPTZ '2026-01-01T00:00:00Z', TIMESTAMPTZ '2026-01-01T00:00:00Z', FALSE
WHERE NOT EXISTS (SELECT 1 FROM carriers WHERE id = 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee' OR code = 'SIMULATOR');

UPDATE carriers SET priority = 0 WHERE id = 'ffffffff-ffff-ffff-ffff-ffffffffffff' OR code = 'GHN';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DELETE FROM carriers WHERE id = 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee' AND code = 'SIMULATOR';");
        }
    }
}
