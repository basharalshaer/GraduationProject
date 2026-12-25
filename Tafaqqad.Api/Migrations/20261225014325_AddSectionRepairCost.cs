using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddSectionRepairCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RepairCostMax",
                table: "ReportSections",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RepairCostMin",
                table: "ReportSections",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RepairCostMax",
                table: "ReportSections");

            migrationBuilder.DropColumn(
                name: "RepairCostMin",
                table: "ReportSections");
        }
    }
}
