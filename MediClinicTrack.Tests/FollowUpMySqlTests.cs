using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

// Task C1 against REAL MySQL: the follow-up note is encrypted in the FollowUps table, and the
// table's rules (CHECK on Status, one follow-up per appointment) hold.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All text is synthetic.
public class FollowUpMySqlTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly IDataProtectionProvider _keys = new EphemeralDataProtectionProvider();

    public FollowUpMySqlTests()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable) ?? "";
        _connectionString = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
    }

    private static bool Enabled =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable));

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options, _keys);

    public async Task InitializeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.MigrateAsync();
        db.Users.Add(new ApplicationUser { Id = "test-patient-1", UserName = "test.patient.1", IsActive = true });
        db.Users.Add(new ApplicationUser { Id = "test-clinician-1", UserName = "test.clinician.1", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Test Practitioner", Specialty = "General", FacilityId = 1, ApplicationUserId = "test-clinician-1" });
        db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "test-patient-1" });
        db.Appointments.Add(new Appointment
        {
            Id = 1, PatientId = 1, PractitionerId = 1,
            StartTime = new DateTime(2026, 12, 10, 9, 0, 0), EndTime = new DateTime(2026, 12, 10, 9, 20, 0),
            Status = AppointmentStatuses.Completed
        });
        db.Appointments.Add(new Appointment
        {
            Id = 2, PatientId = 1, PractitionerId = 1,
            StartTime = new DateTime(2026, 12, 10, 10, 0, 0), EndTime = new DateTime(2026, 12, 10, 10, 20, 0),
            Status = AppointmentStatuses.Completed
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    private async Task SaveFollowUpAsync(int appointmentId, string? note, string status = FollowUpStatuses.Open)
    {
        await using var db = NewContext();
        db.FollowUps.Add(new FollowUp
        {
            AppointmentId = appointmentId,
            DueBy = new DateOnly(2026, 12, 24),
            Note = note,
            Status = status,
            CreatedByUserId = "test-clinician-1"
        });
        await db.SaveChangesAsync();
    }

    [MySqlFact]
    public async Task TheNoteIsStoredAsCiphertext_AndTheAppReadsPlainText()
    {
        await SaveFollowUpAsync(1, "Synthetic note: prefers an afternoon slot");

        await using var db = NewContext();
        var raw = await db.Database.SqlQueryRaw<string>("SELECT `Note` AS `Value` FROM `FollowUps`").SingleAsync();
        var loaded = await db.FollowUps.AsNoTracking().SingleAsync();

        Assert.StartsWith(ProtectedTextConverter.Prefix, raw);
        Assert.DoesNotContain("afternoon", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Synthetic note: prefers an afternoon slot", loaded.Note);
    }

    [MySqlFact]
    public async Task NoNote_IsStoredAsNull_NotAsCiphertext()
    {
        await SaveFollowUpAsync(1, null);

        await using var db = NewContext();
        var isNull = await db.Database.SqlQueryRaw<int>("SELECT (`Note` IS NULL) AS `Value` FROM `FollowUps`").SingleAsync();

        Assert.Equal(1, isNull);
        Assert.Null((await db.FollowUps.AsNoTracking().SingleAsync()).Note);
    }

    [MySqlFact]
    public async Task LongestAllowedNote_SavesWithoutError()
    {
        // 200 four-byte characters: longer ciphertext than any note the form allows.
        var note = string.Concat(Enumerable.Repeat("😀", 200));

        await SaveFollowUpAsync(1, note);

        await using var db = NewContext();
        Assert.Equal(note, (await db.FollowUps.AsNoTracking().SingleAsync()).Note);
    }

    [MySqlFact]
    public async Task SecondFollowUpForTheSameAppointment_IsRejectedByTheDatabase()
    {
        await SaveFollowUpAsync(1, null);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveFollowUpAsync(1, null));
    }

    [MySqlFact]
    public async Task UnknownStatus_IsRejectedByTheCheckConstraint()
    {
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveFollowUpAsync(2, null, "Pending"));
    }
}
