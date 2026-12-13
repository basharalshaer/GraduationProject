using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class PricePerM2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Old rows are flat prices per size band: they can't be read as a price per m2, so they are removed.
            // Offices must enter a new price per m2 for each type. Offices that were Active have no prices now,
            // so they go back to Incomplete (the status is stored, it is not recomputed by itself).
            // Existing bookings keep their own InitialPrice; they don't point at a price row.
            migrationBuilder.Sql("DELETE FROM [OfficePrices]");
            migrationBuilder.Sql("UPDATE [Offices] SET [Status] = 'Incomplete' WHERE [Status] = 'Active'");

            migrationBuilder.DropIndex(
                name: "IX_OfficePrices_OfficeId",
                table: "OfficePrices");

            migrationBuilder.DropColumn(
                name: "SizeBand",
                table: "OfficePrices");

            migrationBuilder.RenameColumn(
                name: "Price",
                table: "OfficePrices",
                newName: "PricePerM2");

            migrationBuilder.CreateIndex(
                name: "IX_OfficePrices_OfficeId_PropertyType",
                table: "OfficePrices",
                columns: new[] { "OfficeId", "PropertyType" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OfficePrices_OfficeId_PropertyType",
                table: "OfficePrices");

            migrationBuilder.RenameColumn(
                name: "PricePerM2",
                table: "OfficePrices",
                newName: "Price");

            migrationBuilder.AddColumn<string>(
                name: "SizeBand",
                table: "OfficePrices",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_OfficePrices_OfficeId",
                table: "OfficePrices",
                column: "OfficeId");
        }
    }
}
