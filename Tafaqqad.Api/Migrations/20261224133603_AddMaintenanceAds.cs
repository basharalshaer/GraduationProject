using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddMaintenanceAds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MaintenanceAds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    WebsiteUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ImagePath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    StartsAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DeactivatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceAds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenanceAds_AdRequests_AdRequestId",
                        column: x => x.AdRequestId,
                        principalTable: "AdRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MaintenanceAdSections",
                columns: table => new
                {
                    AdId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SectionTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceAdSections", x => new { x.AdId, x.SectionTypeId });
                    table.ForeignKey(
                        name: "FK_MaintenanceAdSections_MaintenanceAds_AdId",
                        column: x => x.AdId,
                        principalTable: "MaintenanceAds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MaintenanceAdSections_SectionTypes_SectionTypeId",
                        column: x => x.SectionTypeId,
                        principalTable: "SectionTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceAds_AdRequestId",
                table: "MaintenanceAds",
                column: "AdRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceAds_EndsAt",
                table: "MaintenanceAds",
                column: "EndsAt");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceAdSections_SectionTypeId",
                table: "MaintenanceAdSections",
                column: "SectionTypeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MaintenanceAdSections");

            migrationBuilder.DropTable(
                name: "MaintenanceAds");
        }
    }
}
