using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedLinkPortal.Migrations
{
    /// <inheritdoc />
    public partial class AddTriageNotifyWhenOnline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Add NotifyWhenOnline column to TriageRequests table
            // (Table was created via raw SQL, so we add column manually)
            migrationBuilder.Sql(@"
                ALTER TABLE ""TriageRequests""
                ADD COLUMN IF NOT EXISTS ""NotifyWhenOnline"" boolean NOT NULL DEFAULT false;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                ALTER TABLE ""TriageRequests""
                DROP COLUMN IF EXISTS ""NotifyWhenOnline"";
            ");
        }
    }
}
