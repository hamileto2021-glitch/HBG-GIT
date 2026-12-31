using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSM.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261228020000_VerifiedGmailLink")]
    public partial class VerifiedGmailLink : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>("GmailChallenge", "Users", type: "nvarchar(max)", nullable: true);
            migrationBuilder.AddColumn<string>("VerifiedGmail", "Users", type: "nvarchar(max)", nullable: true);
        }
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("GmailChallenge", "Users");
            migrationBuilder.DropColumn("VerifiedGmail", "Users");
        }
    }
}
