using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class AddCollectionCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MergeCandidate",
                table: "Books");

            migrationBuilder.AddColumn<int>(
                name: "BookCount",
                table: "Collections",
                type: "INTEGER",
                nullable: true,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ChunkCount",
                table: "Collections",
                type: "INTEGER",
                nullable: true,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_Collections_BookCount",
                table: "Collections",
                column: "BookCount");

            migrationBuilder.CreateIndex(
                name: "IX_Collections_ChunkCount",
                table: "Collections",
                column: "ChunkCount");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Collections_BookCount",
                table: "Collections");

            migrationBuilder.DropIndex(
                name: "IX_Collections_ChunkCount",
                table: "Collections");

            migrationBuilder.DropColumn(
                name: "BookCount",
                table: "Collections");

            migrationBuilder.DropColumn(
                name: "ChunkCount",
                table: "Collections");

            migrationBuilder.AddColumn<bool>(
                name: "MergeCandidate",
                table: "Books",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }
    }
}
