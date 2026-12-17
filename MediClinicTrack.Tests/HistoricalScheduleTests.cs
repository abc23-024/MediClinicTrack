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

    // Boundary: one minute before the selected day begins.
    var previousDayStart = yesterday.AddDays(-1)
        .ToDateTime(new TimeOnly(23, 59));

    var previousDayAppointment = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = practitioner.Id,
        StartTime = previousDayStart,
        EndTime = previousDayStart.AddMinutes(20),
        Status = AppointmentStatuses.Completed
    };

    // Boundary: exactly midnight after the selected day.
    var nextDayStart = yesterday.AddDays(1)
        .ToDateTime(TimeOnly.MinValue);

    var nextDayAppointment = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = practitioner.Id,
        StartTime = nextDayStart,
        EndTime = nextDayStart.AddMinutes(20),
        Status = AppointmentStatuses.Completed
    };

    // A separate facility for testing facility isolation.
    var otherFacility = new Facility
    {
        Name = "Other Historical Clinic " + suffix,
        Location = "Test",
        IsActive = true
    };

    var otherPractitioner = new Practitioner
    {
        FullName = "Other Historical Practitioner " + suffix,
        Facility = otherFacility,
        IsActive = true
    };

    db.Practitioners.Add(otherPractitioner);
    await db.SaveChangesAsync();

    // Same selected date, but at a different facility.
    var otherFacilityAppointment = new Appointment
    {
        PatientId = patient.Id,
        PractitionerId = otherPractitioner.Id,
        StartTime = start,
        EndTime = start.AddMinutes(20),
        Status = AppointmentStatuses.Completed
    };

db.Appointments.AddRange(
    cancelled,
    replacement,
    previousDayAppointment,
    nextDayAppointment,
    otherFacilityAppointment);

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

    // Neither adjacent-day boundary record may appear.
    Assert.DoesNotContain(
        board.HistoricalAppointments,
        a => a.AppointmentId == previousDayAppointment.Id);

    Assert.DoesNotContain(
        board.HistoricalAppointments,
        a => a.AppointmentId == nextDayAppointment.Id);

    // The unfiltered historical board must include
    // appointments from other facilities.
    var otherFacilityRecord = Assert.Single(
        board.HistoricalAppointments,
        a => a.AppointmentId == otherFacilityAppointment.Id);

    Assert.Equal(
        otherFacility.Id,
        otherFacilityRecord.FacilityId);

    Assert.Equal(
        AppointmentStatuses.Completed,
        otherFacilityRecord.Status);

    // Retrieve records for the original facility only.
    var filteredRecords =
        await service.GetHistoricalAppointmentsAsync(
            yesterday,
            facility.Id);

    // Exactly the two known appointments must be returned.
    Assert.Equal(2, filteredRecords.Count);

    Assert.Equal(
        new[] { cancelled.Id, replacement.Id }
            .OrderBy(id => id).ToArray(),
        filteredRecords
            .Select(a => a.AppointmentId)
            .OrderBy(id => id).ToArray());

    // Verify statuses independently.
    Assert.Equal(
        AppointmentStatuses.Cancelled,
        Assert.Single(
            filteredRecords,
            a => a.AppointmentId == cancelled.Id).Status);

    Assert.Equal(
        AppointmentStatuses.Completed,
        Assert.Single(
            filteredRecords,
            a => a.AppointmentId == replacement.Id).Status);

    // Every returned record must belong to the selected facility.
    Assert.All(filteredRecords, record =>
        Assert.Equal(facility.Id, record.FacilityId));

    // The appointment at the other facility must be excluded.
    Assert.DoesNotContain(
        filteredRecords,
        a => a.AppointmentId == otherFacilityAppointment.Id);

    // The date boundaries must still be respected.
    Assert.DoesNotContain(
        filteredRecords,
        a => a.AppointmentId == previousDayAppointment.Id);

    Assert.DoesNotContain(
        filteredRecords,
        a => a.AppointmentId == nextDayAppointment.Id);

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
