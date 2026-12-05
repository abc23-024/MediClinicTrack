using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediClinicTrack.Migrations
{
    /// <inheritdoc />
    public partial class AddAppointmentStatusAndBookingConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Appointments_Practitioner_StartTime",
                table: "Appointments");

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "Appointments",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Scheduled")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "OccupiedStartTime",
                table: "Appointments",
                type: "datetime(6)",
                nullable: true,
                computedColumnSql: "CASE WHEN `Status` = 'Cancelled' THEN NULL ELSE `StartTime` END",
                stored: true)
                .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.ComputedColumn);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_Practitioner_StartTime",
                table: "Appointments",
                columns: new[] { "PractitionerId", "StartTime" });

            migrationBuilder.CreateIndex(
                name: "UX_Appointments_Practitioner_OccupiedStartTime",
                table: "Appointments",
                columns: new[] { "PractitionerId", "OccupiedStartTime" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Appointments_Status",
                table: "Appointments",
                sql: "`Status` IN ('Scheduled', 'Completed', 'Missed', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_Practitioner_StartTime",
                table: "Appointments");

            migrationBuilder.DropIndex(
                name: "UX_Appointments_Practitioner_OccupiedStartTime",
                table: "Appointments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Appointments_Status",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "OccupiedStartTime",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Appointments");

            migrationBuilder.CreateIndex(
                name: "UX_Appointments_Practitioner_StartTime",
                table: "Appointments",
                columns: new[] { "PractitionerId", "StartTime" },
                unique: true);
        }
    }
}
