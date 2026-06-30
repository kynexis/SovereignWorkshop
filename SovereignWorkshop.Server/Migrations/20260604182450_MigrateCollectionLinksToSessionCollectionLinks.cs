using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Server.Migrations
{
    /// <inheritdoc />
    public partial class MigrateCollectionLinksToSessionCollectionLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CachedCollectionName",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "CollectionId",
                table: "Sessions");

            migrationBuilder.AddColumn<string>(
                name: "CollectionName",
                table: "SessionCollectionLinks",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CollectionName",
                table: "SessionCollectionLinks");

            migrationBuilder.AddColumn<string>(
                name: "CachedCollectionName",
                table: "Sessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CollectionId",
                table: "Sessions",
                type: "TEXT",
                nullable: true);
        }
    }
}
