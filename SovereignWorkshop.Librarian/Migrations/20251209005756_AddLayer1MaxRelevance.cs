using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class AddLayer1MaxRelevance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Layer1MaxRelevance",
                table: "ArchivalDecisions",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArchivalDecision_Layer1MaxRelevance",
                table: "ArchivalDecisions",
                column: "Layer1MaxRelevance");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ArchivalDecision_Layer1MaxRelevance",
                table: "ArchivalDecisions");

            migrationBuilder.DropColumn(
                name: "Layer1MaxRelevance",
                table: "ArchivalDecisions");
        }
    }
}
