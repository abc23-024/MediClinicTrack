using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

public class FollowUpReportTests
{
    [Fact]
    public async Task CountsPerPractitioner_AndShowsZeroActivity()
    {
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        db.Facilities.Add(new Facility { Id = 1 });
        db.Practitioners.AddRange(
            new Practitioner { Id = 1, FacilityId = 1, FullName = "A" },
            new Practitioner { Id = 2, FacilityId = 1, FullName = "B" });
        var start = new DateTime(2026, 12, 1, 9, 0, 0);
        for (var id = 1; id <= 3; id++)
            db.Appointments.Add(new Appointment { Id = id, PatientId = 1, PractitionerId = 1,
                StartTime = start, EndTime = start.AddMinutes(20), Status = AppointmentStatuses.Completed });
        db.FollowUps.AddRange(
            FollowUp(1, new DateOnly(2026, 12, 10), FollowUpStatuses.Open),
            FollowUp(2, new DateOnly(2026, 12, 20), FollowUpStatuses.Booked),
            FollowUp(3, new DateOnly(2027, 1, 5), FollowUpStatuses.Open));
        await db.SaveChangesAsync();

        var rows = await new FollowUpReportService(db, new ClinicTime(new Clock()))
            .GetAsync(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        Assert.Equal(new FollowUpReportRow("A", 2, 1, 1, 0, 1), rows[0]);
        Assert.Equal(new FollowUpReportRow("B", 0, 0, 0, 0, 0), rows[1]);
    }

    private static FollowUp FollowUp(int appointmentId, DateOnly dueBy, string status) =>
        new() { AppointmentId = appointmentId, DueBy = dueBy, Status = status, CreatedByUserId = "test" };

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    }
}