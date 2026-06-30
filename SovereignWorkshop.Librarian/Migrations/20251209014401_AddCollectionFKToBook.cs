using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class AddCollectionFKToBook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CollectionEntityId",
                table: "Books",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Books_CollectionEntityId",
                table: "Books",
                column: "CollectionEntityId");

            migrationBuilder.AddForeignKey(
                name: "FK_Books_Collections_CollectionEntityId",
                table: "Books",
                column: "CollectionEntityId",
                principalTable: "Collections",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Books_Collections_CollectionEntityId",
                table: "Books");

            migrationBuilder.DropIndex(
                name: "IX_Books_CollectionEntityId",
                table: "Books");

            migrationBuilder.DropColumn(
                name: "CollectionEntityId",
                table: "Books");
        }
    }
}
