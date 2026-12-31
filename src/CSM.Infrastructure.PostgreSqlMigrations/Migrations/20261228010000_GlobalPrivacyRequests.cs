using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261228010000_GlobalPrivacyRequests")]
    public partial class GlobalPrivacyRequests : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AlterColumn<Guid>(
                name: "CompanyId", table: "PrivacyDataRequests", type: "uuid",
                nullable: true, oldClrType: typeof(Guid), oldType: "uuid");

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never assign a fabricated company or delete personal requests on rollback.
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "PrivacyDataRequests" WHERE "CompanyId" IS NULL)
                    THEN RAISE EXCEPTION 'Global requests exist. Rollback blocked.'; END IF;
                END $$;
                """);
            migrationBuilder.AlterColumn<Guid>(
                name: "CompanyId", table: "PrivacyDataRequests", type: "uuid",
                nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
        }
    }
}
