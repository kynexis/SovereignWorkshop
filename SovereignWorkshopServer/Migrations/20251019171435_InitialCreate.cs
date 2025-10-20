using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshopServer.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Messages",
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
                    table.PrimaryKey("PK_Messages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MessageParts",
                columns: table => new
                {
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    DataUri = table.Column<string>(type: "TEXT", nullable: true),
                    MediaType = table.Column<string>(type: "TEXT", nullable: true),
                    GhostChatMessageDtoId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageParts", x => x.Text);
                    table.ForeignKey(
                        name: "FK_MessageParts_Messages_GhostChatMessageDtoId",
                        column: x => x.GhostChatMessageDtoId,
                        principalTable: "Messages",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_MessageParts_GhostChatMessageDtoId",
                table: "MessageParts",
                column: "GhostChatMessageDtoId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MessageParts");

            migrationBuilder.DropTable(
                name: "Messages");
        }
    }
}
