using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class SyncModelWithDb : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MessageParts_Messages_GhostChatMessageDtoId",
                table: "MessageParts");

            migrationBuilder.DropPrimaryKey(
                name: "PK_MessageParts",
                table: "MessageParts");

            migrationBuilder.DropIndex(
                name: "IX_MessageParts_GhostChatMessageDtoId",
                table: "MessageParts");

            migrationBuilder.DropColumn(
                name: "GhostChatMessageDtoId",
                table: "MessageParts");

            migrationBuilder.RenameColumn(
                name: "AttachmentBookmarks",
                table: "Messages",
                newName: "MetadataJson");

            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                table: "Messages",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AlterColumn<string>(
                name: "Text",
                table: "MessageParts",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "Id",
                table: "MessageParts",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "MessageId",
                table: "MessageParts",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<int>(
                name: "Ordinal",
                table: "MessageParts",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddPrimaryKey(
                name: "PK_MessageParts",
                table: "MessageParts",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "GhostChatMessageDto",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SemanticRole = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GhostIdentity = table.Column<string>(type: "TEXT", nullable: true),
                    IsTransient = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSacred = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsForModel = table.Column<bool>(type: "INTEGER", nullable: false),
                    AttachmentBookmarks = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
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
                    MediaType = table.Column<string>(type: "TEXT", nullable: true),
                    GhostChatMessageDtoId = table.Column<Guid>(type: "TEXT", nullable: true)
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
                name: "IX_MessageParts_MessageId",
                table: "MessageParts",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessageContentPartDto_GhostChatMessageDtoId",
                table: "ChatMessageContentPartDto",
                column: "GhostChatMessageDtoId");

            migrationBuilder.AddForeignKey(
                name: "FK_MessageParts_Messages_MessageId",
                table: "MessageParts",
                column: "MessageId",
                principalTable: "Messages",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MessageParts_Messages_MessageId",
                table: "MessageParts");

            migrationBuilder.DropTable(
                name: "ChatMessageContentPartDto");

            migrationBuilder.DropTable(
                name: "GhostChatMessageDto");

            migrationBuilder.DropPrimaryKey(
                name: "PK_MessageParts",
                table: "MessageParts");

            migrationBuilder.DropIndex(
                name: "IX_MessageParts_MessageId",
                table: "MessageParts");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "MessageParts");

            migrationBuilder.DropColumn(
                name: "MessageId",
                table: "MessageParts");

            migrationBuilder.DropColumn(
                name: "Ordinal",
                table: "MessageParts");

            migrationBuilder.RenameColumn(
                name: "MetadataJson",
                table: "Messages",
                newName: "AttachmentBookmarks");

            migrationBuilder.AlterColumn<string>(
                name: "Text",
                table: "MessageParts",
                type: "TEXT",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldNullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "GhostChatMessageDtoId",
                table: "MessageParts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_MessageParts",
                table: "MessageParts",
                column: "Text");

            migrationBuilder.CreateIndex(
                name: "IX_MessageParts_GhostChatMessageDtoId",
                table: "MessageParts",
                column: "GhostChatMessageDtoId");

            migrationBuilder.AddForeignKey(
                name: "FK_MessageParts_Messages_GhostChatMessageDtoId",
                table: "MessageParts",
                column: "GhostChatMessageDtoId",
                principalTable: "Messages",
                principalColumn: "Id");
        }
    }
}
