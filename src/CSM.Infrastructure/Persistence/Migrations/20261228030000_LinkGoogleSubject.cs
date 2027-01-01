using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSM.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261228030000_LinkGoogleSubject")]
    public partial class LinkGoogleSubject : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>("GoogleSubject", "Users", type: "nvarchar(255)", maxLength: 255, nullable: true);
            migrationBuilder.CreateIndex("IX_Users_GoogleSubject", "Users", "GoogleSubject", unique: true, filter: "[GoogleSubject] IS NOT NULL");
        }
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex("IX_Users_GoogleSubject", "Users");
            migrationBuilder.DropColumn("GoogleSubject", "Users");
        }
    }
}
