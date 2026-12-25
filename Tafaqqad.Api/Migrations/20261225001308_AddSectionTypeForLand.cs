using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddSectionTypeForLand : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ForLand",
                table: "SectionTypes",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ForLand",
                table: "SectionTypes");
        }
    }
}
