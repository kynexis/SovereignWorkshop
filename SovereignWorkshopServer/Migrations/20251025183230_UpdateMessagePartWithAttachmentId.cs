using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class UpdateMessagePartWithAttachmentId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AttachmentId",
                table: "MessageParts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MessageParts_AttachmentId",
                table: "MessageParts",
                column: "AttachmentId");

            migrationBuilder.AddForeignKey(
                name: "FK_MessageParts_Attachments_AttachmentId",
                table: "MessageParts",
                column: "AttachmentId",
                principalTable: "Attachments",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MessageParts_Attachments_AttachmentId",
                table: "MessageParts");

            migrationBuilder.DropIndex(
                name: "IX_MessageParts_AttachmentId",
                table: "MessageParts");

            migrationBuilder.DropColumn(
                name: "AttachmentId",
                table: "MessageParts");
        }
    }
}
