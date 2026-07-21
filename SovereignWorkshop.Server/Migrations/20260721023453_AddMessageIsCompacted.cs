using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageIsCompacted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsCompacted",
                table: "Messages",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsCompacted",
                table: "Messages");
        }
    }
}
