using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tafaqqad.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAiExplanationToReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AiAttempts",
                table: "InspectionReports",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AiExplanationJson",
                table: "InspectionReports",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiGeneratedAt",
                table: "InspectionReports",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiModel",
                table: "InspectionReports",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiStatus",
                table: "InspectionReports",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "None");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiAttempts",
                table: "InspectionReports");

            migrationBuilder.DropColumn(
                name: "AiExplanationJson",
                table: "InspectionReports");

            migrationBuilder.DropColumn(
                name: "AiGeneratedAt",
                table: "InspectionReports");

            migrationBuilder.DropColumn(
                name: "AiModel",
                table: "InspectionReports");

            migrationBuilder.DropColumn(
                name: "AiStatus",
                table: "InspectionReports");
        }
    }
}
