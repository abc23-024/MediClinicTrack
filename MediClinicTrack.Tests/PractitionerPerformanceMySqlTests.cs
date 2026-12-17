using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

public class PractitionerPerformanceMySqlTests
{
    [MySqlFact]
    public async Task RepeatConsultationsCountOncePerPatientOnMySql()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection)).Options;
        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            var facility = new Facility { Name = "Synthetic report clinic", Location = "Test" };
            var practitioner = new Practitioner { FullName = "Synthetic practitioner", Facility = facility };
            var patient = new Patient { FullName = "Synthetic patient", IdType = "Passport", IdNumber = "TEST1234",
                ApplicationUser = new ApplicationUser { UserName = "synthetic-patient" }, DateOfBirth = new DateOnly(1990, 1, 1) };
            foreach (var hour in new[] { 9, 10 })
            {
                var start = new DateTime(2026, 12, 1, hour, 0, 0);
                db.Appointments.Add(new Appointment { Patient = patient, Practitioner = practitioner,
                    StartTime = start, EndTime = start.AddMinutes(20), Status = AppointmentStatuses.Completed });
            }
            await db.SaveChangesAsync();
            var clock = new ClinicTime(TimeProvider.System);
            var filters = new ManagerReportPageService(db, clock, new ManagerReportService(db, clock));
            var page = await new PractitionerPerformanceService(db, clock, filters)
                .GetAsync(facility.Id, practitioner.Id, "2026-12-01", "2026-12-01", default);
            Assert.Equal(new PractitionerPerformanceRow(practitioner.FullName, 1, 2, 0, 0, 0, 0),
                Assert.Single(page.Rows));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
