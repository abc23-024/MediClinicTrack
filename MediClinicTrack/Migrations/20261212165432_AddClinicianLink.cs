using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediClinicTrack.Migrations
{
    /// <inheritdoc />
    public partial class AddClinicianLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApplicationUserId",
                table: "Practitioners",
                type: "varchar(255)",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Practitioners_ApplicationUserId",
                table: "Practitioners",
                column: "ApplicationUserId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Practitioners_AspNetUsers_ApplicationUserId",
                table: "Practitioners",
                column: "ApplicationUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Practitioners_AspNetUsers_ApplicationUserId",
                table: "Practitioners");

            migrationBuilder.DropIndex(
                name: "IX_Practitioners_ApplicationUserId",
                table: "Practitioners");

            migrationBuilder.DropColumn(
                name: "ApplicationUserId",
                table: "Practitioners");
        }
    }
}
