using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class ConfigurePettyCashTransaction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_CostCodes_CostCodeId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_PettyCashAccounts_PettyCashAccountId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_Users_ApprovedByUserId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_Users_CreatedByUserId",
                table: "PettyCashTransactions");

            migrationBuilder.AlterColumn<string>(
                name: "TransactionType",
                table: "PettyCashTransactions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Remarks",
                table: "PettyCashTransactions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ReferenceNumber",
                table: "PettyCashTransactions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Description",
                table: "PettyCashTransactions",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<decimal>(
                name: "BalanceBefore",
                table: "PettyCashTransactions",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "BalanceAfter",
                table: "PettyCashTransactions",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "PettyCashTransactions",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_CostCodes_CostCodeId",
                table: "PettyCashTransactions",
                column: "CostCodeId",
                principalTable: "CostCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_PettyCashAccounts_PettyCashAccountId",
                table: "PettyCashTransactions",
                column: "PettyCashAccountId",
                principalTable: "PettyCashAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_Users_ApprovedByUserId",
                table: "PettyCashTransactions",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_Users_CreatedByUserId",
                table: "PettyCashTransactions",
                column: "CreatedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_CostCodes_CostCodeId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_PettyCashAccounts_PettyCashAccountId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_Users_ApprovedByUserId",
                table: "PettyCashTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_PettyCashTransactions_Users_CreatedByUserId",
                table: "PettyCashTransactions");

            migrationBuilder.AlterColumn<string>(
                name: "TransactionType",
                table: "PettyCashTransactions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AlterColumn<string>(
                name: "Remarks",
                table: "PettyCashTransactions",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ReferenceNumber",
                table: "PettyCashTransactions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AlterColumn<string>(
                name: "Description",
                table: "PettyCashTransactions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(1000)",
                oldMaxLength: 1000);

            migrationBuilder.AlterColumn<decimal>(
                name: "BalanceBefore",
                table: "PettyCashTransactions",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(19,4)",
                oldPrecision: 19,
                oldScale: 4);

            migrationBuilder.AlterColumn<decimal>(
                name: "BalanceAfter",
                table: "PettyCashTransactions",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(19,4)",
                oldPrecision: 19,
                oldScale: 4);

            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "PettyCashTransactions",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(19,4)",
                oldPrecision: 19,
                oldScale: 4);

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_CostCodes_CostCodeId",
                table: "PettyCashTransactions",
                column: "CostCodeId",
                principalTable: "CostCodes",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_PettyCashAccounts_PettyCashAccountId",
                table: "PettyCashTransactions",
                column: "PettyCashAccountId",
                principalTable: "PettyCashAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_Users_ApprovedByUserId",
                table: "PettyCashTransactions",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_PettyCashTransactions_Users_CreatedByUserId",
                table: "PettyCashTransactions",
                column: "CreatedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
