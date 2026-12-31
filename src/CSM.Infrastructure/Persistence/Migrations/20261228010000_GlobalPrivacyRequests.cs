using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSM.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261228010000_GlobalPrivacyRequests")]
    public partial class GlobalPrivacyRequests : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AlterColumn<Guid>(
                name: "CompanyId", table: "PrivacyDataRequests", type: "uniqueidentifier",
                nullable: true, oldClrType: typeof(Guid), oldType: "uniqueidentifier");

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never assign a fabricated company or delete personal requests on rollback.
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [PrivacyDataRequests] WHERE [CompanyId] IS NULL) THROW 51000, 'Global requests exist. Rollback blocked.', 1;");
            migrationBuilder.AlterColumn<Guid>(
                name: "CompanyId", table: "PrivacyDataRequests", type: "uniqueidentifier",
                nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
        }
    }
}
