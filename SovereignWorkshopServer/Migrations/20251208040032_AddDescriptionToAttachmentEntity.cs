using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class AddDescriptionToAttachmentEntity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Attachments",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Description",
                table: "Attachments");
        }
    }
}
