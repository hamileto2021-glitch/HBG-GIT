using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddPettyCashAccountCodeUniqueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PettyCashAccounts_CompanyId",
                table: "PettyCashAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_PettyCashAccounts_CompanyId_AccountCode",
                table: "PettyCashAccounts",
                columns: new[] { "CompanyId", "AccountCode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PettyCashAccounts_CompanyId_AccountCode",
                table: "PettyCashAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_PettyCashAccounts_CompanyId",
                table: "PettyCashAccounts",
                column: "CompanyId");
        }
    }
}
