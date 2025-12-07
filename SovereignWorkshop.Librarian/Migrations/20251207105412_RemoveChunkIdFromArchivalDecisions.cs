using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class RemoveChunkIdFromArchivalDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ArchivalDecisions_RevelationItemId_ChunkId",
                table: "ArchivalDecisions");

            migrationBuilder.DropColumn(
                name: "ChunkId",
                table: "ArchivalDecisions");

            migrationBuilder.CreateIndex(
                name: "IX_ArchivalDecisions_RevelationItemId",
                table: "ArchivalDecisions",
                column: "RevelationItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ArchivalDecisions_RevelationItemId",
                table: "ArchivalDecisions");

            migrationBuilder.AddColumn<Guid>(
                name: "ChunkId",
                table: "ArchivalDecisions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArchivalDecisions_RevelationItemId_ChunkId",
                table: "ArchivalDecisions",
                columns: new[] { "RevelationItemId", "ChunkId" },
                unique: true);
        }
    }
}
