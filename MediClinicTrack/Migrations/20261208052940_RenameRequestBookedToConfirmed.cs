using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediClinicTrack.Migrations
{
    /// <inheritdoc />
    public partial class RenameRequestBookedToConfirmed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AppointmentRequests_Status",
                table: "AppointmentRequests");

            // US05: the request status "Booked" is now called "Confirmed". Move existing rows
            // over before the new CHECK constraint is added, or adding it would fail.
            migrationBuilder.Sql(
                "UPDATE `AppointmentRequests` SET `Status` = 'Confirmed' WHERE `Status` = 'Booked';");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AppointmentRequests_Status",
                table: "AppointmentRequests",
                sql: "`Status` IN ('Pending', 'Confirmed', 'Declined', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AppointmentRequests_Status",
                table: "AppointmentRequests");

            migrationBuilder.Sql(
                "UPDATE `AppointmentRequests` SET `Status` = 'Booked' WHERE `Status` = 'Confirmed';");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AppointmentRequests_Status",
                table: "AppointmentRequests",
                sql: "`Status` IN ('Pending', 'Booked', 'Declined', 'Cancelled')");
        }
    }
}
