using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class AddArchiveLineServerMessageId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ServerMessageId",
                table: "ArchiveLines",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveLines_ServerMessageId",
                table: "ArchiveLines",
                column: "ServerMessageId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ArchiveLines_ServerMessageId",
                table: "ArchiveLines");

            migrationBuilder.DropColumn(
                name: "ServerMessageId",
                table: "ArchiveLines");
        }
    }
}
