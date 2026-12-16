using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddOfficeSeal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SealUrl",
                table: "Offices",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SealUrl",
                table: "InspectionReports",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            // No office has a seal yet, so every live office goes back to Incomplete until it uploads one
            migrationBuilder.Sql(
                "UPDATE Offices SET Status = 'Incomplete' WHERE Status = 'Active' AND SealUrl IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SealUrl",
                table: "Offices");

            migrationBuilder.DropColumn(
                name: "SealUrl",
                table: "InspectionReports");
        }
    }
}
