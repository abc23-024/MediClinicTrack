using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// US04 task 4.5/4.6: two receptionists booking the same slot at the same moment.
//
// These tests need a REAL MySQL server: the in-memory database has no unique index,
// so it can't show what happens when MySQL refuses the second booking.
// They are skipped unless MCT_TEST_MYSQL is set to a server connection string, e.g.
//   MCT_TEST_MYSQL="Server=127.0.0.1;Port=3306;User=root;Password=;"
// Each test creates its own throwaway database (mct_test_<random>) and deletes it afterwards.
// All names below are synthetic.

// A [Fact] that is skipped when no MySQL connection string is configured.
public sealed class MySqlFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "MCT_TEST_MYSQL";

    public MySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            Skip = $"Set {EnvironmentVariable} to a MySQL connection string to run this test.";
        }
    }
}

public class BookingConcurrencyTests : IAsyncLifetime
{
    // Monday 7 Dec 2026, 09:00 clinic time. The clock says a week earlier, so it is in the future.
    private static readonly DateTime NineAm = new(2026, 12, 7, 9, 0, 0);
    private static readonly DateTimeOffset LastWeek = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;

    public BookingConcurrencyTests()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable) ?? "";
        _connectionString = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
    }

    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    // Runs once, just before the context it is attached to saves: it books the same slot
    // through a SEPARATE context first. This is "receptionist B clicked a moment earlier",
    // made deterministic so the test never depends on timing.
    private sealed class OtherReceptionistBooksFirst(Func<ApplicationDbContext> newContext, DateTime start)
        : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await using var other = newContext();
                other.Appointments.Add(new Appointment
                {
                    PatientId = 1,
                    PractitionerId = 1,
                    StartTime = start,
                    EndTime = start.AddMinutes(20)
                });
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }

    private ApplicationDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .AddInterceptors(interceptors)
            .Options);

    private static BookingService NewBookingService(ApplicationDbContext db)
    {
        var clock = new ClinicTime(new FixedTime(LastWeek));
        var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
        return new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
    }

    // One facility, one practitioner (Mon 08:00-16:00, 20-minute slots), one patient.
    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)))
            return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();

        db.Users.Add(new ApplicationUser { Id = "test-user-1", UserName = "test.patient.1", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", FacilityId = 1, IsActive = true });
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
            Id = 1,
            FullName = "Test Patient One",
            IdType = "Omang",
            IdNumber = "TEST0001",
            ApplicationUserId = "test-user-1"
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)))
            return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    private static BookingRequest NineAmRequest() => new()
    {
        PatientId = 1,
        PractitionerId = 1,
        FacilityId = 1,
        StartTime = NineAm
    };

    [MySqlFact]
    public async Task TwoReceptionists_SameSlot_SecondGetsSlotAlreadyTaken()
    {
        await using var receptionistA = NewContext(new OtherReceptionistBooksFirst(() => NewContext(), NineAm));

        var result = await NewBookingService(receptionistA).BookAppointmentAsync(NineAmRequest());

        Assert.False(result.Success);
        Assert.True(result.IsSlotTaken, result.Message);
        Assert.Contains("already taken", result.Message, StringComparison.OrdinalIgnoreCase);

        await using var check = NewContext();
        Assert.Equal(1, await check.Appointments.CountAsync());
    }

    [MySqlFact]
    public async Task AfterSlotTaken_TheFailedBookingIsNotRetriedOnTheNextSave()
    {
        await using var receptionistA = NewContext(new OtherReceptionistBooksFirst(() => NewContext(), NineAm));
        await NewBookingService(receptionistA).BookAppointmentAsync(NineAmRequest());

        // The failed appointment must have been detached, so this save does nothing.
        Assert.DoesNotContain(receptionistA.ChangeTracker.Entries<Appointment>(), e => e.State == EntityState.Added);
        await receptionistA.SaveChangesAsync();

        await using var check = NewContext();
        Assert.Equal(1, await check.Appointments.CountAsync());
    }

    [MySqlFact]
    public async Task NoRace_FreeSlot_BooksNormally()
    {
        await using var db = NewContext();

        var result = await NewBookingService(db).BookAppointmentAsync(NineAmRequest());

        Assert.True(result.Success, result.Message);
        await using var check = NewContext();
        var saved = await check.Appointments.SingleAsync();
        Assert.Equal(NineAm.AddMinutes(20), saved.EndTime);
    }
}
