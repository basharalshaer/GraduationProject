using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddReportItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ReportItemId",
                table: "ReportPhotos",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SectionItemTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SectionTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SectionItemTypes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SectionItemTypes_SectionTypes_SectionTypeId",
                        column: x => x.SectionTypeId,
                        principalTable: "SectionTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportSectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CustomName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    Rating = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportItems_ReportSections_ReportSectionId",
                        column: x => x.ReportSectionId,
                        principalTable: "ReportSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ReportItems_SectionItemTypes_ItemTypeId",
                        column: x => x.ItemTypeId,
                        principalTable: "SectionItemTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportPhotos_ReportItemId",
                table: "ReportPhotos",
                column: "ReportItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportItems_ItemTypeId",
                table: "ReportItems",
                column: "ItemTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportItems_ReportSectionId_ItemTypeId",
                table: "ReportItems",
                columns: new[] { "ReportSectionId", "ItemTypeId" },
                unique: true,
                filter: "[ItemTypeId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SectionItemTypes_SectionTypeId_NameAr",
                table: "SectionItemTypes",
                columns: new[] { "SectionTypeId", "NameAr" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ReportPhotos_ReportItems_ReportItemId",
                table: "ReportPhotos",
                column: "ReportItemId",
                principalTable: "ReportItems",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ReportPhotos_ReportItems_ReportItemId",
                table: "ReportPhotos");

            migrationBuilder.DropTable(
                name: "ReportItems");

            migrationBuilder.DropTable(
                name: "SectionItemTypes");

            migrationBuilder.DropIndex(
                name: "IX_ReportPhotos_ReportItemId",
                table: "ReportPhotos");

            migrationBuilder.DropColumn(
                name: "ReportItemId",
                table: "ReportPhotos");
        }
    }
}
