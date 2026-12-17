using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Tasks A3 + A4 against REAL MySQL: one receptionist cancels an appointment while another
// moves it, at the same moment. Both guard the original with a conditional UPDATE on its row,
// so exactly one wins each round:
// - cancel wins: the original is Cancelled and the reschedule's new appointment never exists
//   (its transaction rolled back);
// - reschedule wins: the original is Cancelled, exactly one new Scheduled appointment exists,
//   and the cancel gets a friendly "not cancelled" answer.
// Either way there are no orphaned appointments and exactly one audit row of the winning kind.
// Each round's appointment also answers a Booked follow-up (task C3, PR #63 review): cancel
// wins -> the follow-up is Open again with no booked appointment; reschedule wins -> it stays
// Booked and points at the new appointment. Never duplicated, never orphaned.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All names are synthetic.
public class RescheduleCancelRaceMySqlTests : IAsyncLifetime
{
    // Monday 7 Dec 2026 in clinic time. The clock says a week earlier, so it is in the future.
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    private const int Rounds = 12;   // 08:00-16:00 in 20-minute slots: two slots per round

    // The attended (Completed) appointments the follow-ups come from: one per round, because
    // FollowUps.AppointmentId is unique. Monday 30 Nov 2026, in the past for the clock.
    private static readonly DateOnly LastMonday = new(2026, 11, 30);
    private const int FirstAttendedAppointmentId = 1001;
    private static int AttendedAppointmentId(int round) => FirstAttendedAppointmentId + round;
    private static DateOnly FollowUpDueBy(int round) => Monday.AddDays(7 + round);
    private static string FollowUpNote(int round) => $"Synthetic follow-up note {round:D2}";
    private const string ClinicianUserId = "test-clinician-1";

    private readonly string _connectionString;
    // One key set for every context: the request's reason is encrypted, and the cancel reads it.
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    public RescheduleCancelRaceMySqlTests()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable) ?? "";
        _connectionString = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
    }

    private static bool Enabled =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable));

    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static readonly ClinicTime Clock = new(new FixedTime(LastWeek));

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options, _protection);

    private static ReschedulingService RescheduleService(ApplicationDbContext db)
    {
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, Clock);
        var booking = new BookingService(db, slots, Clock, NullLogger<BookingService>.Instance);
        return new ReschedulingService(db, slots, booking, new AuditService(db), Clock);
    }

    private static AppointmentCancellationService CancelService(ApplicationDbContext db) =>
        new(db, Clock, NullLogger<AppointmentCancellationService>.Instance);

    private static DateTime SlotAt(int index) => Monday.ToDateTime(new TimeOnly(8, 0)).AddMinutes(20 * index);

    // One facility, one practitioner (Mon 08:00-16:00, 20-minute slots), one patient, one
    // clinician, two receptionist accounts and one past Completed appointment per round.
    // Each round adds its own appointment and the follow-up booked as it.
    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();

        db.Users.AddRange(
            new ApplicationUser { Id = "test-patient-1", UserName = "test.patient.1", IsActive = true },
            new ApplicationUser { Id = ClinicianUserId, UserName = "test.clinician.1", IsActive = true },
            new ApplicationUser { Id = "test-reception-a", UserName = "test.reception.a", IsActive = true },
            new ApplicationUser { Id = "test-reception-b", UserName = "test.reception.b", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = true, ApplicationUserId = ClinicianUserId });
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = 1,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(16),
            SlotLengthMinutes = 20
        });
        db.Patients.Add(new Patient
        {
            Id = 1, FullName = "Test Patient One", IdType = "Passport", IdNumber = "TEST0001",
            DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "test-patient-1"
        });
        for (var round = 0; round < Rounds; round++)
        {
            var attendedStart = LastMonday.ToDateTime(new TimeOnly(8, 0)).AddMinutes(20 * round);
            db.Appointments.Add(new Appointment
            {
                Id = AttendedAppointmentId(round), PatientId = 1, PractitionerId = 1,
                StartTime = attendedStart, EndTime = attendedStart.AddMinutes(20),
                Status = AppointmentStatuses.Completed
            });
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    [MySqlFact]
    public async Task CancelAndRescheduleAtOnce_ExactlyOneWins_EveryRound()
    {
        var cancelWins = 0;
        var rescheduleWins = 0;

        for (var round = 0; round < Rounds; round++)
        {
            var originalStart = SlotAt(2 * round);
            var targetStart = SlotAt(2 * round + 1);
            var (originalId, requestId) = await AddConfirmedAppointmentAsync(round, originalStart);
            var followUpId = await AddBookedFollowUpAsync(round, originalId);
            var (cancelledBefore, rescheduledBefore) = await AuditCountsAsync();

            // Both start together on their own connections; no forced timing, so the
            // winner varies from round to round.
            await using var dbCancel = NewContext();
            await using var dbMove = NewContext();
            var cancelTask = Task.Run(() => CancelService(dbCancel)
                .CancelAsync(originalId, CancellationReasons.PatientRequested, "test-reception-a"));
            var moveTask = Task.Run(() => RescheduleService(dbMove)
                .RescheduleAsync(originalId, 1, targetStart.ToString("yyyy-MM-ddTHH:mm"), "test-reception-b"));
            await Task.WhenAll(cancelTask, moveTask);
            var cancel = cancelTask.Result;
            var move = moveTask.Result;

            // Exactly one succeeds.
            var moved = move.Kind == RescheduleOutcomeKind.Rescheduled;
            Assert.True(cancel.Success ^ moved,
                $"Round {round}: cancel {(cancel.Success ? "succeeded" : "failed")}, reschedule {move.Kind}.");

            await using var check = NewContext();
            var original = await check.Appointments.AsNoTracking().SingleAsync(a => a.Id == originalId);
            var atTarget = await check.Appointments.AsNoTracking()
                .Where(a => a.PractitionerId == 1 && a.StartTime == targetStart).ToListAsync();
            var (cancelledAfter, rescheduledAfter) = await AuditCountsAsync();
            // Fresh context, so this is what the database holds, not a cached copy.
            var followUp = await check.FollowUps.AsNoTracking().SingleAsync(f => f.Id == followUpId);

            // The follow-up's own details never change, whoever wins.
            Assert.Equal(AttendedAppointmentId(round), followUp.AppointmentId);
            Assert.Equal(FollowUpDueBy(round), followUp.DueBy);
            Assert.Equal(ClinicianUserId, followUp.CreatedByUserId);
            Assert.Equal(FollowUpNote(round), followUp.Note);

            // Either way the original ends up Cancelled.
            Assert.Equal(AppointmentStatuses.Cancelled, original.Status);

            if (cancel.Success)
            {
                cancelWins++;
                // The move was rolled back: its appointment does not exist at all.
                Assert.Contains(move.Kind, new[] { RescheduleOutcomeKind.ChangedByOther, RescheduleOutcomeKind.Refused });
                Assert.Empty(atTarget);
                Assert.Equal(requestId, original.AppointmentRequestId);
                Assert.Equal(CancellationReasons.PatientRequested, original.CancellationReason);
                Assert.Equal(cancelledBefore + 1, cancelledAfter);
                Assert.Equal(rescheduledBefore, rescheduledAfter);
                // The follow-up is reopened: reception must book the patient again.
                Assert.Equal(FollowUpStatuses.Open, followUp.Status);
                Assert.Null(followUp.BookedAppointmentId);
            }
            else
            {
                rescheduleWins++;
                // The cancel got a friendly "not cancelled" answer, not an error page.
                Assert.False(cancel.NotFound);
                Assert.Contains(cancel.Message, new[]
                {
                    CancellationResult.ConcurrentChange().Message,
                    "Only scheduled appointments can be cancelled."
                });
                var newAppointment = Assert.Single(atTarget);
                Assert.Equal(move.NewAppointmentId, newAppointment.Id);
                Assert.Equal(AppointmentStatuses.Scheduled, newAppointment.Status);
                Assert.Equal(requestId, newAppointment.AppointmentRequestId);   // the link moved
                Assert.Null(original.AppointmentRequestId);
                Assert.Null(original.CancellationReason);   // released by the move, not cancelled with a reason
                Assert.Equal(cancelledBefore, cancelledAfter);
                Assert.Equal(rescheduledBefore + 1, rescheduledAfter);
                // The follow-up is still booked, now as the new appointment.
                Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
                Assert.Equal(move.NewAppointmentId, followUp.BookedAppointmentId);
                Assert.Equal(newAppointment.Id, followUp.BookedAppointmentId);
            }

            // No orphans: the patient has the round's original plus at most the one new
            // appointment, and at most one appointment is Scheduled.
            var thisRound = await check.Appointments.AsNoTracking()
                .Where(a => a.StartTime == originalStart || a.StartTime == targetStart).ToListAsync();
            Assert.Equal(cancel.Success ? 1 : 2, thisRound.Count);
            Assert.Equal(cancel.Success ? 0 : 1, thisRound.Count(a => a.Status == AppointmentStatuses.Scheduled));

            // Exactly one follow-up for this round: none duplicated, none left on the
            // cancelled original, and one in total per round so far.
            Assert.Single(await check.FollowUps.AsNoTracking()
                .Where(f => f.AppointmentId == AttendedAppointmentId(round)).ToListAsync());
            Assert.False(await check.FollowUps.AnyAsync(f => f.BookedAppointmentId == originalId));
            Assert.Equal(round + 1, await check.FollowUps.CountAsync());
        }

        // Across all rounds: one appointment per round plus one per successful move, nothing else
        // (the seeded Completed appointments from last week are not part of the race).
        await using var final = NewContext();
        var raceDayStart = Monday.ToDateTime(TimeOnly.MinValue);
        Assert.Equal(Rounds + rescheduleWins, await final.Appointments.CountAsync(a => a.StartTime >= raceDayStart));
        Assert.Equal(Rounds, await final.Appointments.CountAsync(a => a.Status == AppointmentStatuses.Completed));
        Assert.Equal(cancelWins, await final.AuditEntries.CountAsync(a => a.Action == AuditAction.AppointmentCancelled));
        Assert.Equal(rescheduleWins, await final.AuditEntries.CountAsync(a => a.Action == AuditAction.AppointmentRescheduled));
        Assert.Equal(Rounds, await final.FollowUps.CountAsync());
        Assert.Equal(cancelWins, await final.FollowUps.CountAsync(f => f.Status == FollowUpStatuses.Open && f.BookedAppointmentId == null));
        Assert.Equal(rescheduleWins, await final.FollowUps.CountAsync(f => f.Status == FollowUpStatuses.Booked && f.BookedAppointmentId != null));
    }

    // A Scheduled appointment confirmed from its own request (so both services' request
    // handling is exercised).
    private async Task<(int AppointmentId, int RequestId)> AddConfirmedAppointmentAsync(int round, DateTime start)
    {
        await using var db = NewContext();
        var request = new AppointmentRequest
        {
            TrackingReference = $"MCT-TEST-RACE-{round:D2}",
            Status = AppointmentRequestStatuses.Confirmed,
            FacilityId = 1,
            TargetDate = Monday,
            Reason = "Synthetic reason for visit",
            PatientId = 1
        };
        db.AppointmentRequests.Add(request);
        await db.SaveChangesAsync();

        var appointment = new Appointment
        {
            PatientId = 1, PractitionerId = 1,
            StartTime = start, EndTime = start.AddMinutes(20),
            Status = AppointmentStatuses.Scheduled, AppointmentRequestId = request.Id
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return (appointment.Id, request.Id);
    }

    // The clinician's follow-up from this round's Completed appointment, already booked as the
    // round's Scheduled appointment (as FollowUpBookingService would leave it).
    private async Task<int> AddBookedFollowUpAsync(int round, int bookedAppointmentId)
    {
        await using var db = NewContext();
        var followUp = new FollowUp
        {
            AppointmentId = AttendedAppointmentId(round),
            DueBy = FollowUpDueBy(round),
            Note = FollowUpNote(round),
            Status = FollowUpStatuses.Booked,
            BookedAppointmentId = bookedAppointmentId,
            CreatedByUserId = ClinicianUserId
        };
        db.FollowUps.Add(followUp);
        await db.SaveChangesAsync();
        return followUp.Id;
    }

    private async Task<(int Cancelled, int Rescheduled)> AuditCountsAsync()
    {
        await using var db = NewContext();
        return (await db.AuditEntries.CountAsync(a => a.Action == AuditAction.AppointmentCancelled),
                await db.AuditEntries.CountAsync(a => a.Action == AuditAction.AppointmentRescheduled));
    }
}
