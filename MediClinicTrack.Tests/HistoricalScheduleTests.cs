using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class HistoricalScheduleTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public HistoricalScheduleTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    
    
[Fact]
public async Task HistoricalBoard_UsesHistoricalMode()
{
    // Arrange: create independent synthetic test data.
    var suffix = Guid.NewGuid().ToString("N");

    var email = await TestUsers.CreatePatientAsync(
        _factory,
        "Synthetic Historical Patient",
        suffix);

    using var scope = _factory.Services.CreateScope();

    var db = scope.ServiceProvider
        .GetRequiredService<ApplicationDbContext>();

    var service = scope.ServiceProvider
        .GetRequiredService<ScheduleService>();

    var yesterday = service.Today().AddDays(-1);

    var patient = await db.Patients
        .Include(p => p.ApplicationUser)
        .SingleAsync(p => p.ApplicationUser.Email == email);

    var facility = new Facility
    {
        Name = "Historical Test Clinic " + suffix,
        Location = "Test",
        IsActive = true
    };

    var practitioner = new Practitioner
    {
        FullName = "Synthetic Historical Practitioner " + suffix,
        Facility = facility,
        IsActive = false
    };

    db.Practitioners.Add(practitioner);
    await db.SaveChangesAsync();

    // Deliberately do not create any working hours.

    var start = yesterday.ToDateTime(new TimeOnly(9, 0));

    // Original appointment that was cancelled.
    var cancelled = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = practitioner.Id,
        StartTime = start,
        EndTime = start.AddMinutes(20),
        Status = AppointmentStatuses.Cancelled,
        CancellationReason = CancellationReasons.PatientRequested
    };

    // Replacement appointment occupying the same slot.
    var replacement = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = practitioner.Id,
        StartTime = start,
        EndTime = start.AddMinutes(20),
        Status = AppointmentStatuses.Completed
    };

    // Appointment belonging to an adjacent day.
    var adjacentStart = start.AddDays(-1);

    var adjacent = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = practitioner.Id,
        StartTime = adjacentStart,
        EndTime = adjacentStart.AddMinutes(20),
        Status = AppointmentStatuses.Completed
    };

    db.Appointments.AddRange(
        cancelled,
        replacement,
        adjacent);

    await db.SaveChangesAsync();

    // Independently verify the practitioner has no working hours.
    Assert.False(practitioner.IsActive);

    Assert.False(await db.WorkingHours.AnyAsync(
        w => w.PractitionerId == practitioner.Id));

    // Act: retrieve the historical board.
    db.ChangeTracker.Clear();

    var board = await service.GetBoardAsync(yesterday);

    // Assert: the board is in historical mode.
    Assert.True(board.IsHistorical);
    Assert.Equal(yesterday, board.Date);

    // Isolate records belonging to the seeded practitioner.
    var records = board.HistoricalAppointments
        .Where(a => a.PractitionerId == practitioner.Id)
        .ToList();

    Assert.Equal(2, records.Count);

    // Expected IDs come from seeded records, not the service.
    Assert.Equal(
        new[] { cancelled.Id, replacement.Id }
            .OrderBy(id => id).ToArray(),
        records.Select(a => a.AppointmentId)
            .OrderBy(id => id).ToArray());

    var cancelledRecord = Assert.Single(
    records, a => a.AppointmentId == cancelled.Id);

var replacementRecord = Assert.Single(
    records, a => a.AppointmentId == replacement.Id);

    // Both records must retain their original statuses.
    Assert.Equal(
        AppointmentStatuses.Cancelled,
        cancelledRecord.Status);

    Assert.Equal(
        AppointmentStatuses.Completed,
        replacementRecord.Status);

    // Both records must retain the same historical slot.
    Assert.Equal(start, cancelledRecord.StartTime);
    Assert.Equal(start, replacementRecord.StartTime);

    Assert.Equal(start.AddMinutes(20), cancelledRecord.EndTime);
    Assert.Equal(start.AddMinutes(20), replacementRecord.EndTime);

    // Historical records must include inactive practitioners.
    Assert.All(records, record =>
    {
        Assert.False(record.PractitionerIsActive);
        Assert.Equal(practitioner.Id, record.PractitionerId);
        Assert.Equal(facility.Id, record.FacilityId);
    });

    // The adjacent-day appointment must not appear.
    Assert.DoesNotContain(
        board.HistoricalAppointments,
        a => a.AppointmentId == adjacent.Id);

    Assert.Equal(
        board.HistoricalAppointments.Count,
        board.HistoricalAppointmentCount);
}



    [Fact]
    public async Task TodayBoard_RetainsExistingScheduleMode()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var board = await service.GetBoardAsync(service.Today());

        Assert.False(board.IsHistorical);
        Assert.Empty(board.HistoricalAppointments);
    }

    [Fact]
    public async Task FutureBoard_RetainsExistingScheduleMode()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var tomorrow = service.Today().AddDays(1);

        var board = await service.GetBoardAsync(tomorrow);

        Assert.False(board.IsHistorical);
        Assert.Empty(board.HistoricalAppointments);
    }

    [Fact]
    public async Task UnknownFacility_ReturnsNoHistoricalRecords()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var records = await service.GetHistoricalAppointmentsAsync(
            service.Today().AddDays(-1),
            int.MaxValue);

        Assert.Empty(records);
    }
}
