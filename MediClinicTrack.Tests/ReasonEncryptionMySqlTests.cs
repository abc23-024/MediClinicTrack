using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

// US02 task 2.4 against REAL MySQL: what is actually in the AppointmentRequests table.
// Skipped unless MCT_TEST_MYSQL is set (CI sets it). Uses its own throwaway database.
// All text is synthetic.
public class ReasonEncryptionMySqlTests : IAsyncLifetime
{
    private readonly string _connectionString;
    private readonly IDataProtectionProvider _keys = new EphemeralDataProtectionProvider();

    public ReasonEncryptionMySqlTests()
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
        db.Users.Add(new ApplicationUser { Id = "test-user-1", UserName = "test.patient.1", IsActive = true });
        db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
        db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "test-user-1" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    private async Task SaveRequestAsync(string reason)
    {
        await using var db = NewContext();
        db.AppointmentRequests.Add(new AppointmentRequest
        {
            TrackingReference = "MCT-TEST-" + Guid.NewGuid().ToString("N")[..8],
            PatientId = 1,
            FacilityId = 1,
            TargetDate = new DateOnly(2026, 12, 10),
            Reason = reason
        });
        await db.SaveChangesAsync();
    }

    [MySqlFact]
    public async Task TheDatabaseHoldsCiphertext_AndTheAppReadsPlainText()
    {
        await SaveRequestAsync("Synthetic sore throat and fever");

        await using var db = NewContext();
        var raw = await db.Database.SqlQueryRaw<string>("SELECT `Reason` AS `Value` FROM `AppointmentRequests`").SingleAsync();
        var loaded = await db.AppointmentRequests.AsNoTracking().SingleAsync();

        Assert.StartsWith(ProtectedTextConverter.Prefix, raw);
        Assert.DoesNotContain("sore throat", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Synthetic sore throat and fever", loaded.Reason);
    }

    [MySqlFact]
    public async Task LongestAllowedReason_SavesWithoutError()
    {
        // 500 three-byte characters: the longest ciphertext the form can produce.
        var reason = new string('中', 500);

        await SaveRequestAsync(reason);

        await using var db = NewContext();
        Assert.Equal(reason, (await db.AppointmentRequests.AsNoTracking().SingleAsync()).Reason);
    }
}
