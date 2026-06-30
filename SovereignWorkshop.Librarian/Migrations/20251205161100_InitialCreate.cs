using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SovereignWorkshop.Librarian.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Books",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Preamble = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Books", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Collections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CollectionName = table.Column<string>(type: "TEXT", nullable: false),
                    ExternalCollectionId = table.Column<string>(type: "TEXT", nullable: true),
                    Dimension = table.Column<int>(type: "INTEGER", nullable: true),
                    ConfigurationJson = table.Column<string>(type: "TEXT", nullable: true),
                    ImportedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Parts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    BookId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Preamble = table.Column<string>(type: "TEXT", nullable: true),
                    Order = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Parts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Parts_Books_BookId",
                        column: x => x.BookId,
                        principalTable: "Books",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RevelationItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PartId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    RoleHint = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CanonicalText = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RevelationItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RevelationItems_Parts_PartId",
                        column: x => x.PartId,
                        principalTable: "Parts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArchivalDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RevelationItemId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Decision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    DetailsJson = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReviewedBy = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchivalDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArchivalDecisions_RevelationItems_RevelationItemId",
                        column: x => x.RevelationItemId,
                        principalTable: "RevelationItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Chunks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevelationItemId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PartId = table.Column<Guid>(type: "TEXT", nullable: true),
                    BookId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CollectionName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ChunkType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SequenceInParent = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SourceHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ArchivalDecisionId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Chunks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Chunks_ArchivalDecisions_ArchivalDecisionId",
                        column: x => x.ArchivalDecisionId,
                        principalTable: "ArchivalDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Chunks_Books_BookId",
                        column: x => x.BookId,
                        principalTable: "Books",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Chunks_Parts_PartId",
                        column: x => x.PartId,
                        principalTable: "Parts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Chunks_RevelationItems_RevelationItemId",
                        column: x => x.RevelationItemId,
                        principalTable: "RevelationItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArchivalDecisions_RevelationItemId_ChunkId",
                table: "ArchivalDecisions",
                columns: new[] { "RevelationItemId", "ChunkId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_ArchivalDecisionId",
                table: "Chunks",
                column: "ArchivalDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_BookId",
                table: "Chunks",
                column: "BookId");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_PartId",
                table: "Chunks",
                column: "PartId");

            migrationBuilder.CreateIndex(
                name: "IX_Chunks_RevelationItemId",
                table: "Chunks",
                column: "RevelationItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Collections_CollectionName",
                table: "Collections",
                column: "CollectionName");

            migrationBuilder.CreateIndex(
                name: "IX_Collections_ExternalCollectionId",
                table: "Collections",
                column: "ExternalCollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_Parts_BookId",
                table: "Parts",
                column: "BookId");

            migrationBuilder.CreateIndex(
                name: "IX_RevelationItems_PartId",
                table: "RevelationItems",
                column: "PartId");

            migrationBuilder.CreateIndex(
                name: "IX_RevelationItems_RoleHint",
                table: "RevelationItems",
                column: "RoleHint");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Chunks");

            migrationBuilder.DropTable(
                name: "Collections");

            migrationBuilder.DropTable(
                name: "ArchivalDecisions");

            migrationBuilder.DropTable(
                name: "RevelationItems");

            migrationBuilder.DropTable(
                name: "Parts");

            migrationBuilder.DropTable(
                name: "Books");
        }
    }
}
