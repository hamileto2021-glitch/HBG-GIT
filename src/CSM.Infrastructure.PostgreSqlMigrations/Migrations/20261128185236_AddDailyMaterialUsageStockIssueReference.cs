using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyMaterialUsageStockIssueReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "StockIssueMovementId",
                table: "DailyMaterialUsages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DailyMaterialUsages_StockIssueMovementId",
                table: "DailyMaterialUsages",
                column: "StockIssueMovementId");

            migrationBuilder.AddForeignKey(
                name: "FK_DailyMaterialUsages_StockMovements_StockIssueMovementId",
                table: "DailyMaterialUsages",
                column: "StockIssueMovementId",
                principalTable: "StockMovements",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_DailyMaterialUsages_StockMovements_StockIssueMovementId",
                table: "DailyMaterialUsages");

            migrationBuilder.DropIndex(
                name: "IX_DailyMaterialUsages_StockIssueMovementId",
                table: "DailyMaterialUsages");

            migrationBuilder.DropColumn(
                name: "StockIssueMovementId",
                table: "DailyMaterialUsages");
        }
    }
}
