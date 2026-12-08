using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowAuctionWinnerReplacementNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_AuctionId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_ResultId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_WinningBidId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_AuctionId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_OrderId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_ResultId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_WinningBidId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_AuctionId",
                table: "AuctionWinnerDispatches",
                column: "AuctionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_ResultId",
                table: "AuctionWinnerDispatches",
                column: "ResultId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_WinningBidId",
                table: "AuctionWinnerDispatches",
                column: "WinningBidId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_AuctionId",
                table: "AuctionSellerResultDispatches",
                column: "AuctionId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_OrderId",
                table: "AuctionSellerResultDispatches",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_ResultId",
                table: "AuctionSellerResultDispatches",
                column: "ResultId");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_WinningBidId",
                table: "AuctionSellerResultDispatches",
                column: "WinningBidId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_AuctionId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_ResultId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionWinnerDispatches_WinningBidId",
                table: "AuctionWinnerDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_AuctionId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_OrderId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_ResultId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.DropIndex(
                name: "IX_AuctionSellerResultDispatches_WinningBidId",
                table: "AuctionSellerResultDispatches");

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_AuctionId",
                table: "AuctionWinnerDispatches",
                column: "AuctionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_ResultId",
                table: "AuctionWinnerDispatches",
                column: "ResultId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionWinnerDispatches_WinningBidId",
                table: "AuctionWinnerDispatches",
                column: "WinningBidId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_AuctionId",
                table: "AuctionSellerResultDispatches",
                column: "AuctionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_OrderId",
                table: "AuctionSellerResultDispatches",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_ResultId",
                table: "AuctionSellerResultDispatches",
                column: "ResultId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuctionSellerResultDispatches_WinningBidId",
                table: "AuctionSellerResultDispatches",
                column: "WinningBidId",
                unique: true);
        }
    }
}
