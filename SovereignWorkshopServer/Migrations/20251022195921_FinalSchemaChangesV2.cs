using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class FinalSchemaChangesV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChatMessageContentPartDto");

            migrationBuilder.DropTable(
                name: "GhostChatMessageDto");

            migrationBuilder.DropColumn(
                name: "MessagesJson",
                table: "Sessions");

            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                table: "Attachments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_ClientMessageId",
                table: "Messages",
                column: "ClientMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_Attachments_SessionId",
                table: "Attachments",
                column: "SessionId");

            migrationBuilder.AddForeignKey(
                name: "FK_Attachments_Sessions_SessionId",
                table: "Attachments",
                column: "SessionId",
                principalTable: "Sessions",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Attachments_Sessions_SessionId",
                table: "Attachments");

            migrationBuilder.DropIndex(
                name: "IX_Messages_ClientMessageId",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Attachments_SessionId",
                table: "Attachments");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "Attachments");

            migrationBuilder.AddColumn<string>(
                name: "MessagesJson",
                table: "Sessions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "GhostChatMessageDto",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AttachmentBookmarks = table.Column<string>(type: "TEXT", nullable: true),
                    ClientMessageId = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    GhostIdentity = table.Column<string>(type: "TEXT", nullable: true),
                    IsForModel = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSacred = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsTransient = table.Column<bool>(type: "INTEGER", nullable: false),
                    SemanticRole = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GhostChatMessageDto", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ChatMessageContentPartDto",
                columns: table => new
                {
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    DataUri = table.Column<string>(type: "TEXT", nullable: true),
                    GhostChatMessageDtoId = table.Column<Guid>(type: "TEXT", nullable: true),
                    MediaType = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatMessageContentPartDto", x => x.Text);
                    table.ForeignKey(
                        name: "FK_ChatMessageContentPartDto_GhostChatMessageDto_GhostChatMessageDtoId",
                        column: x => x.GhostChatMessageDtoId,
                        principalTable: "GhostChatMessageDto",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessageContentPartDto_GhostChatMessageDtoId",
                table: "ChatMessageContentPartDto",
                column: "GhostChatMessageDtoId");
        }
    }
}
