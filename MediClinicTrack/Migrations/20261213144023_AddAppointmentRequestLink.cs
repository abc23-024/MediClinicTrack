using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediClinicTrack.Migrations
{
    /// <inheritdoc />
    public partial class AddAppointmentRequestLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AppointmentRequestId",
                table: "Appointments",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_AppointmentRequestId",
                table: "Appointments",
                column: "AppointmentRequestId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Appointments_AppointmentRequests_AppointmentRequestId",
                table: "Appointments",
                column: "AppointmentRequestId",
                principalTable: "AppointmentRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Appointments_AppointmentRequests_AppointmentRequestId",
                table: "Appointments");

            migrationBuilder.DropIndex(
                name: "IX_Appointments_AppointmentRequestId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "AppointmentRequestId",
                table: "Appointments");
        }
    }
}
