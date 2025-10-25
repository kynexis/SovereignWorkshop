using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class RenameIsSacredToDoNotSummarize : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "IsSacred",
                table: "Messages",
                newName: "DoNotSummarize");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "DoNotSummarize",
                table: "Messages",
                newName: "IsSacred");
        }
    }
}
