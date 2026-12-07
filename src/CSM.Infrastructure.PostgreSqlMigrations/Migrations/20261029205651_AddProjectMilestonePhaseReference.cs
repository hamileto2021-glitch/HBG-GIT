using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectMilestonePhaseReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ProjectPhaseId, its index, and its foreign key
            // are already created by InitialPostgreSql.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // These objects belong to InitialPostgreSql.
            // Do not remove them when reverting this migration.
        }
    }
}
