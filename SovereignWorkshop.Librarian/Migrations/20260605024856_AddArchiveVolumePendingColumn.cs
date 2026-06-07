using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class AddArchiveVolumePendingColumn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Pending",
                table: "ArchiveVolumes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Pending",
                table: "ArchiveVolumes");
        }
    }
}
