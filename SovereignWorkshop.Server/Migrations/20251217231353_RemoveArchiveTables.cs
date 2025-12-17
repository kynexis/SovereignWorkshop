using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Server.Migrations
{
    /// <inheritdoc />
    public partial class RemoveArchiveTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArchiveLines");

            migrationBuilder.DropTable(
                name: "RollingSummaries");

            migrationBuilder.DropTable(
                name: "ArchiveVolumes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArchiveVolumes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchiveVolumes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RollingSummaries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SummaryText = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RollingSummaries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ArchiveLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VolumeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    JsonLine = table.Column<string>(type: "TEXT", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchiveLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArchiveLines_ArchiveVolumes_VolumeId",
                        column: x => x.VolumeId,
                        principalTable: "ArchiveVolumes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveLines_VolumeId_Sequence",
                table: "ArchiveLines",
                columns: new[] { "VolumeId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RollingSummaries_ConversationId",
                table: "RollingSummaries",
                column: "ConversationId");
        }
    }
}
