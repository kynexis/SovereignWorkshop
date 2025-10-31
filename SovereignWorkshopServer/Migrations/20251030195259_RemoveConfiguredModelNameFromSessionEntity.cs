using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class RemoveConfiguredModelNameFromSessionEntity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConfiguredModelName",
                table: "Sessions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ConfiguredModelName",
                table: "Sessions",
                type: "TEXT",
                nullable: true);
        }
    }
}
