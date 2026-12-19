using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddStockMovementReferenceUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~",
                table: "StockMovements",
                columns: new[] { "CompanyId", "ReferenceType", "MovementType", "ReferenceNumber" },
                unique: true,
                filter: "\"ReferenceNumber\" IS NOT NULL AND \"ReferenceType\" = 'StockTransfer'");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_ReferenceNumber",
                table: "StockMovements",
                columns: new[] { "CompanyId", "ReferenceType", "ReferenceNumber" },
                unique: true,
                filter: "\"ReferenceNumber\" IS NOT NULL AND \"ReferenceType\" IN ('StockIssue', 'StockReturn', 'StockAdjustment')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_ReferenceNumber",
                table: "StockMovements");
        }
    }
}
