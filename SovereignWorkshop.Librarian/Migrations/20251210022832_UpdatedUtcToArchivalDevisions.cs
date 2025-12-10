using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class UpdatedUtcToArchivalDevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedUtc",
                table: "ArchivalDecisions",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UpdatedUtc",
                table: "ArchivalDecisions");
        }
    }
}
