using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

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

public class FixedHistoricalAppFactory : TestAppFactory
{
    // 2026-12-17 10:00 UTC = 2026-12-17 12:00 Botswana clinic time (UTC+2).
    public static readonly DateTime UtcNow = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new FixedTimeProvider(UtcNow)));
    }

    internal sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }
}

public class HistoricalStatusIntegrationTests : IClassFixture<FixedHistoricalAppFactory>
{
    private readonly FixedHistoricalAppFactory _factory;

    public HistoricalStatusIntegrationTests(FixedHistoricalAppFactory factory) => _factory = factory;

    [Fact]
    public async Task HistoricalProjection_DistinguishesRescheduledFromOrdinaryCancellation_UsingAuditEvidence()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var email = await TestUsers.CreatePatientAsync(_factory, $"Synthetic A4 Patient {suffix}", $"A4P{suffix}");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var schedule = scope.ServiceProvider.GetRequiredService<ScheduleService>();

        var patient = await db.Patients.Include(p => p.ApplicationUser)
            .SingleAsync(p => p.ApplicationUser.Email == email);
        var facility = new Facility { Name = $"Synthetic A4 Clinic {suffix}", Location = "Test", IsActive = true };
        var practitioner = new Practitioner
        {
            FullName = $"Synthetic A4 Practitioner {suffix}",
            Facility = facility,
            IsActive = true
        };
        db.Practitioners.Add(practitioner);
        await db.SaveChangesAsync();

        // Wednesday 16 Dec 2026 working hours (08:00-16:00) so rescheduling can move to 14:00.
        var yesterday = new DateOnly(2026, 12, 16);
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitioner.Id,
            DayOfWeek = yesterday.DayOfWeek,
            StartTime = new TimeSpan(8, 0, 0),
            EndTime = new TimeSpan(16, 0, 0),
            SlotLengthMinutes = 20
        });

        var rescheduledStart = yesterday.ToDateTime(new TimeOnly(9, 0));
        var cancelledStart = yesterday.ToDateTime(new TimeOnly(10, 0));
        var scheduledStart = yesterday.ToDateTime(new TimeOnly(11, 0));

        var rescheduledOriginal = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitioner.Id,
            StartTime = rescheduledStart,
            EndTime = rescheduledStart.AddMinutes(20),
            Status = AppointmentStatuses.Scheduled
        };
        var ordinaryCancelled = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitioner.Id,
            StartTime = cancelledStart,
            EndTime = cancelledStart.AddMinutes(20),
            Status = AppointmentStatuses.Scheduled
        };
        var scheduledPast = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitioner.Id,
            StartTime = scheduledStart,
            EndTime = scheduledStart.AddMinutes(20),
            Status = AppointmentStatuses.Scheduled
        };
        db.Appointments.AddRange(rescheduledOriginal, ordinaryCancelled, scheduledPast);
        await db.SaveChangesAsync();

        // Perform the reschedule and ordinary cancellation on 15 Dec (before 16 Dec starts).
        var earlyClock = new ClinicTime(
            new FixedHistoricalAppFactory.FixedTimeProvider(new DateTime(2026, 12, 15, 6, 0, 0, DateTimeKind.Utc)));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, earlyClock);
        var booking = new BookingService(db, slots, earlyClock, NullLogger<BookingService>.Instance);
        var rescheduleService = new ReschedulingService(db, slots, booking, new AuditService(db), earlyClock);
        var cancelService = new AppointmentCancellationService(db, earlyClock, NullLogger<AppointmentCancellationService>.Instance);

        var move = await rescheduleService.RescheduleAsync(
            rescheduledOriginal.Id, practitioner.Id, "2026-12-16T14:00", "test-reception");
        Assert.Equal(RescheduleOutcomeKind.Rescheduled, move.Kind);
        var replacementId = move.NewAppointmentId!.Value;

        var cancelOrdinary = await cancelService.CancelAsync(
            ordinaryCancelled.Id, CancellationReasons.PatientRequested, "test-reception");
        Assert.True(cancelOrdinary.Success);

        // Even if the replacement appointment is later cancelled ordinarily, it must read "Cancelled", not "Rescheduled".
        var cancelReplacement = await cancelService.CancelAsync(
            replacementId, CancellationReasons.PatientRequested, "test-reception");
        Assert.True(cancelReplacement.Success);

        // Seed an unrelated reschedule audit entry at the exact same time as ordinaryCancelled to prove
        // detection never guesses from matching timestamps.
        db.AuditEntries.Add(new AuditEntry
        {
            OccurredAt = new DateTime(2026, 12, 15, 7, 0, 0, DateTimeKind.Utc),
            ActorUserId = "test-reception",
            Action = AuditAction.AppointmentRescheduled,
            Summary = ReschedulingService.AuditSummary(999999, cancelledStart, 999998, yesterday.ToDateTime(new TimeOnly(15, 0)))
        });
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();

        var records = await schedule.GetHistoricalAppointmentsAsync(yesterday, facility.Id);
        Assert.Equal(4, records.Count);

        var originalRow = Assert.Single(records, r => r.AppointmentId == rescheduledOriginal.Id);
        Assert.Equal(AppointmentStatuses.Cancelled, originalRow.Status);
        Assert.True(originalRow.IsRescheduled);
        Assert.Equal("Rescheduled", originalRow.DisplayStatus);
        Assert.True(originalRow.IsReadOnly);
        Assert.False(originalRow.CanCancel);
        Assert.False(originalRow.CanReschedule);

        // Rescheduling leaves CancellationReason null on the original appointment.
        var persistedOriginal = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == rescheduledOriginal.Id);
        Assert.Null(persistedOriginal.CancellationReason);

        var ordinaryRow = Assert.Single(records, r => r.AppointmentId == ordinaryCancelled.Id);
        Assert.Equal(AppointmentStatuses.Cancelled, ordinaryRow.Status);
        Assert.False(ordinaryRow.IsRescheduled);
        Assert.Equal("Cancelled", ordinaryRow.DisplayStatus);

        var replacementRow = Assert.Single(records, r => r.AppointmentId == replacementId);
        Assert.Equal(AppointmentStatuses.Cancelled, replacementRow.Status);
        Assert.False(replacementRow.IsRescheduled);
        Assert.Equal("Cancelled", replacementRow.DisplayStatus);

        var awaitingRow = Assert.Single(records, r => r.AppointmentId == scheduledPast.Id);
        Assert.Equal(AppointmentStatuses.Scheduled, awaitingRow.Status);
        Assert.False(awaitingRow.IsRescheduled);
        Assert.Equal("Awaiting outcome", awaitingRow.DisplayStatus);

        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        foreach (var path in new[] { "/Reception/Schedule", "/Reception/Schedule/Data" })
        {
            var html = await client.GetStringAsync($"{path}?date=2026-12-16");
            Assert.Contains("Appointment history", html);
            Assert.Contains($"<td>{practitioner.FullName}</td>", html);
            Assert.Contains("<td>Rescheduled</td>", html);
            Assert.Contains("<td>Cancelled</td>", html);
            Assert.Contains("<td>Awaiting outcome</td>", html);
            Assert.DoesNotContain("/Cancel", html);
            Assert.DoesNotContain("/Reschedule", html);
        }

        var empty = await client.GetStringAsync("/Reception/Schedule?date=2026-12-14");
        Assert.Contains("No appointments were recorded for", empty);
        Assert.DoesNotContain("open for booking", empty);
    }

    [Fact]
    public async Task TodaySchedule_ShowsAwaitingOutcomeAndDisablesActions_ForPastAndExactStartSlots()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var email = await TestUsers.CreatePatientAsync(_factory, $"Synthetic Today Patient {suffix}", $"A4T{suffix}");

        Appointment pastAppt;
        Appointment exactAppt;
        Appointment futureAppt;
        var today = new DateOnly(2026, 12, 17);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var patient = await db.Patients.Include(p => p.ApplicationUser)
                .SingleAsync(p => p.ApplicationUser.Email == email);
            var facility = new Facility { Name = $"Synthetic Today Clinic {suffix}", Location = "Test", IsActive = true };
            var practitioner = new Practitioner
            {
                FullName = $"Synthetic Today Practitioner {suffix}",
                Facility = facility,
                IsActive = true
            };
            db.Practitioners.Add(practitioner);
            await db.SaveChangesAsync();

            db.WorkingHours.Add(new WorkingHours
            {
                PractitionerId = practitioner.Id,
                DayOfWeek = today.DayOfWeek,
                StartTime = new TimeSpan(8, 0, 0),
                EndTime = new TimeSpan(16, 0, 0),
                SlotLengthMinutes = 20
            });

            var pastStart = today.ToDateTime(new TimeOnly(9, 0));
            var exactStart = today.ToDateTime(new TimeOnly(12, 0));   // exact clinic clock time
            var futureStart = today.ToDateTime(new TimeOnly(14, 0));

            pastAppt = new Appointment { PatientId = patient.Id, PractitionerId = practitioner.Id, StartTime = pastStart, EndTime = pastStart.AddMinutes(20), Status = AppointmentStatuses.Scheduled };
            exactAppt = new Appointment { PatientId = patient.Id, PractitionerId = practitioner.Id, StartTime = exactStart, EndTime = exactStart.AddMinutes(20), Status = AppointmentStatuses.Scheduled };
            futureAppt = new Appointment { PatientId = patient.Id, PractitionerId = practitioner.Id, StartTime = futureStart, EndTime = futureStart.AddMinutes(20), Status = AppointmentStatuses.Scheduled };

            db.Appointments.AddRange(pastAppt, exactAppt, futureAppt);
            await db.SaveChangesAsync();

            var schedule = scope.ServiceProvider.GetRequiredService<ScheduleService>();
            var board = await schedule.GetBoardAsync(today);
            Assert.False(board.IsHistorical);

            var cells = board.Facilities
                .Single(f => f.FacilityId == facility.Id)
                .Columns.Single()
                .Cells;

            Assert.True(cells[pastStart].HasStarted);
            Assert.Equal("Awaiting outcome", cells[pastStart].DisplayStatus);
            Assert.False(cells[pastStart].CanReschedule);

            Assert.True(cells[exactStart].HasStarted);
            Assert.Equal("Awaiting outcome", cells[exactStart].DisplayStatus);
            Assert.False(cells[exactStart].CanReschedule);

            Assert.False(cells[futureStart].HasStarted);
            Assert.Equal("Scheduled", cells[futureStart].DisplayStatus);
            Assert.True(cells[futureStart].CanReschedule);
        }

        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var html = await client.GetStringAsync("/Reception/Schedule?date=2026-12-17");

        Assert.Contains("(Awaiting outcome)", html);
        Assert.Contains($"id=\"reschedule-{futureAppt.Id}\"", html);
        Assert.Contains($"/Reception/Appointments/{futureAppt.Id}/Cancel", html);

        Assert.DoesNotContain($"id=\"reschedule-{pastAppt.Id}\"", html);
        Assert.DoesNotContain($"/Reception/Appointments/{pastAppt.Id}/Cancel", html);
        Assert.DoesNotContain($"id=\"reschedule-{exactAppt.Id}\"", html);
        Assert.DoesNotContain($"/Reception/Appointments/{exactAppt.Id}/Cancel", html);

        // Underlying stored status remains Scheduled for all three.
        using (var verifyScope = _factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Appointments.AsNoTracking()
                .Where(a => a.Id == pastAppt.Id || a.Id == exactAppt.Id || a.Id == futureAppt.Id)
                .Select(a => a.Status)
                .ToListAsync();
            Assert.Equal(3, stored.Count);
            Assert.All(stored, s => Assert.Equal(AppointmentStatuses.Scheduled, s));
        }
    }
}

public class HistoricalScheduleMySqlTests
{
    [MySqlFact]
    public async Task HistoricalProjection_AuditRescheduleDetection_TranslatesOnMySql()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection))
            .Options;
        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();

            var user = new ApplicationUser { UserName = "a4-mysql-patient", IsActive = true };
            var facility = new Facility { Name = "Synthetic A4 MySQL Clinic", Location = "Test" };
            var practitioner = new Practitioner { FullName = "Synthetic A4 MySQL Practitioner", Facility = facility };
            var patient = new Patient
            {
                FullName = "Synthetic A4 MySQL Patient",
                IdType = "Passport",
                IdNumber = "A4MYSQL1",
                DateOfBirth = new DateOnly(1990, 1, 1),
                ApplicationUser = user
            };
            db.Users.Add(user);
            db.Practitioners.Add(practitioner);
            db.Patients.Add(patient);
            await db.SaveChangesAsync();

            var day = new DateOnly(2026, 12, 16);
            var start1 = day.ToDateTime(new TimeOnly(9, 0));
            var start2 = day.ToDateTime(new TimeOnly(10, 0));
            var rescheduled = new Appointment
            {
                PatientId = patient.Id,
                PractitionerId = practitioner.Id,
                StartTime = start1,
                EndTime = start1.AddMinutes(20),
                Status = AppointmentStatuses.Cancelled
            };
            var cancelled = new Appointment
            {
                PatientId = patient.Id,
                PractitionerId = practitioner.Id,
                StartTime = start2,
                EndTime = start2.AddMinutes(20),
                Status = AppointmentStatuses.Cancelled,
                CancellationReason = CancellationReasons.PatientRequested
            };
            db.Appointments.AddRange(rescheduled, cancelled);
            await db.SaveChangesAsync();

            db.AuditEntries.AddRange(
                new AuditEntry
                {
                    OccurredAt = new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc),
                    ActorUserId = user.Id,
                    Action = AuditAction.AppointmentRescheduled,
                    Summary = ReschedulingService.AuditSummary(rescheduled.Id, start1, 999, day.ToDateTime(new TimeOnly(14, 0)))
                },
                new AuditEntry
                {
                    OccurredAt = new DateTime(2026, 12, 15, 8, 5, 0, DateTimeKind.Utc),
                    ActorUserId = user.Id,
                    Action = AuditAction.AppointmentCancelled,
                    Summary = $"Appointment #{cancelled.Id} cancelled."
                });
            await db.SaveChangesAsync();

            var clock = new ClinicTime(TimeProvider.System);
            var schedule = new ScheduleService(db, new SlotService(db, NullLogger<SlotService>.Instance, clock), clock);

            var rows = await schedule.GetHistoricalAppointmentsAsync(day, facility.Id);

            var r1 = Assert.Single(rows, r => r.AppointmentId == rescheduled.Id);
            Assert.True(r1.IsRescheduled);
            Assert.Equal("Rescheduled", r1.DisplayStatus);

            var r2 = Assert.Single(rows, r => r.AppointmentId == cancelled.Id);
            Assert.False(r2.IsRescheduled);
            Assert.Equal("Cancelled", r2.DisplayStatus);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
