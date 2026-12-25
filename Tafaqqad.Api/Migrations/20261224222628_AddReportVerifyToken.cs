using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddReportVerifyToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "VerifyToken",
                table: "InspectionReports",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InspectionReports_VerifyToken",
                table: "InspectionReports",
                column: "VerifyToken",
                unique: true,
                filter: "[VerifyToken] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InspectionReports_VerifyToken",
                table: "InspectionReports");

            migrationBuilder.DropColumn(
                name: "VerifyToken",
                table: "InspectionReports");
        }
    }
}
