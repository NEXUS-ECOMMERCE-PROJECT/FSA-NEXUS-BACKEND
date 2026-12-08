using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Commerce.Infrastructure.Persistence.Migrations;

public partial class AddCartItemShopAddedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ShopAddedAt",
            table: "CartItems",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE "CartItems" AS item
            SET "ShopAddedAt" = shop."FirstAddedAt"
            FROM (
                SELECT "CartId", "SellerId", MIN("AddedAt") AS "FirstAddedAt"
                FROM "CartItems"
                WHERE NOT "IsDeleted"
                GROUP BY "CartId", "SellerId"
            ) AS shop
            WHERE item."CartId" = shop."CartId"
                AND item."SellerId" = shop."SellerId"
                AND NOT item."IsDeleted";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("Removing ShopAddedAt would discard saved cart shop positions.");
    }
}
