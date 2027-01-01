using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyLevelProcurementAndInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockItems_ConstructionSiteId_MaterialId",
                table: "StockItems");

            migrationBuilder.RenameIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~",
                table: "StockMovements",
                newName: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Refere~1");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "StockItems",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "PurchaseOrders",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "GoodsReceipts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~",
                table: "StockMovements",
                columns: new[] { "CompanyId", "ReferenceType", "MovementType", "ReferenceId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockItems_CompanyId_MaterialId",
                table: "StockItems",
                columns: new[] { "CompanyId", "MaterialId" },
                unique: true,
                filter: "\"ConstructionSiteId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockItems_ConstructionSiteId_MaterialId",
                table: "StockItems",
                columns: new[] { "ConstructionSiteId", "MaterialId" },
                unique: true,
                filter: "\"ConstructionSiteId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.Sql("""
                LOCK TABLE "StockItems", "PurchaseOrders", "GoodsReceipts"
                IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "StockItems"
                        WHERE "ConstructionSiteId" IS NULL
                    ) OR EXISTS (
                        SELECT 1 FROM "PurchaseOrders"
                        WHERE "ConstructionSiteId" IS NULL
                    ) OR EXISTS (
                        SELECT 1 FROM "GoodsReceipts"
                        WHERE "ConstructionSiteId" IS NULL
                    ) THEN
                        RAISE EXCEPTION
                            'Company-level records prevent rollback. Reconciliation is required.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockItems_CompanyId_MaterialId",
                table: "StockItems");

            migrationBuilder.DropIndex(
                name: "IX_StockItems_ConstructionSiteId_MaterialId",
                table: "StockItems");

            migrationBuilder.RenameIndex(
                name: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Refere~1",
                table: "StockMovements",
                newName: "IX_StockMovements_CompanyId_ReferenceType_MovementType_Referen~");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "StockItems",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "PurchaseOrders",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ConstructionSiteId",
                table: "GoodsReceipts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockItems_ConstructionSiteId_MaterialId",
                table: "StockItems",
                columns: new[] { "ConstructionSiteId", "MaterialId" },
                unique: true);
        }
    }
}
