using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Task B3: Appointment outcomes report — totals only, Manager role.
// Uses the same clinic-time convention as ConfirmTests.Day (UTC+2).
public class AppointmentOutcomesReportTests : IClassFixture<TestAppFactory>
{
    private const string Url = "/Manager/Reports/AppointmentOutcomes";
    private readonly TestAppFactory _factory;

    public AppointmentOutcomesReportTests(TestAppFactory factory) => _factory = factory;

    private static DateOnly Today =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime);

    private static DateTime At(DateOnly day, int hour = 9, int minute = 0) =>
        day.ToDateTime(new TimeOnly(hour, minute));

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // 1. Known dataset: counts and no-show rate match the D2 Percent formatter.
    [Fact]
    public async Task Report_ShowsExpectedCounts_AndNoShowRate_OnKnownDataset()
    {
        var facilityId = AddFacility();
        var practitioner = AddPractitioner(facilityId, isActive: true);
        var patientId = await CreatePatientAsync("Known Patient");

        var yesterday = Today.AddDays(-1);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 9), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 10), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 11), AppointmentStatuses.Missed);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 12), AppointmentStatuses.Cancelled);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 13), AppointmentStatuses.Scheduled);

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var html = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");

        Assert.Contains("id=\"outcomes-total\">5<", html);
        Assert.Contains("id=\"outcomes-completed\">2<", html);
        Assert.Contains("id=\"outcomes-missed\">1<", html);
        Assert.Contains("id=\"outcomes-cancelled\">1<", html);
        Assert.Contains("id=\"outcomes-awaiting\">1<", html);
        Assert.Contains("id=\"outcomes-no-show\">33.3%<", html); // 1/3
    }

    // 2. N/A no-show when denominator is zero.
    [Fact]
    public async Task Report_ShowsNoAttendanceRecorded_WhenNoShowDenominatorIsZero()
    {
        var facilityId = AddFacility();
        var practitioner = AddPractitioner(facilityId, isActive: true);
        var patientId = await CreatePatientAsync("No Outcomes Patient");

        var yesterday = Today.AddDays(-1);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 9), AppointmentStatuses.Cancelled);

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var html = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");

        Assert.Contains("id=\"outcomes-no-show\">No attendance recorded<", html);
    }

    // 3. Awaiting outcome counts only past-start Scheduled.
    [Fact]
    public async Task Report_CountsOnlyPastScheduled_AsAwaitingOutcome()
    {
        var facilityId = AddFacility();
        var practitioner = AddPractitioner(facilityId, isActive: true);
        var patientId = await CreatePatientAsync("Awaiting Patient");

        var yesterday = Today.AddDays(-1);
        var tomorrow = Today.AddDays(1);

        AddAppointment(patientId, practitioner.Id, At(yesterday, 9), AppointmentStatuses.Scheduled);   // awaiting
        AddAppointment(patientId, practitioner.Id, At(tomorrow, 9), AppointmentStatuses.Scheduled);   // future, not awaiting
        AddAppointment(patientId, practitioner.Id, At(yesterday, 10), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 11), AppointmentStatuses.Missed);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 12), AppointmentStatuses.Cancelled);

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var html = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={yesterday:yyyy-MM-dd}&to={tomorrow:yyyy-MM-dd}");

        Assert.Contains("id=\"outcomes-awaiting\">1<", html);
    }

    // 4. Facility + practitioner + inclusive date range.
    [Fact]
    public async Task Report_Filters_ByFacility_Practitioner_AndInclusiveDateRange()
    {
        var facilityA = AddFacility();
        var facilityB = AddFacility();
        var practitionerA = AddPractitioner(facilityA, isActive: true);
        var practitionerB = AddPractitioner(facilityA, isActive: true);
        var practitionerOther = AddPractitioner(facilityB, isActive: true);
        var patientId = await CreatePatientAsync("Filters Patient");

        var yesterday = Today.AddDays(-1);
        var twoDaysAgo = Today.AddDays(-2);

        AddAppointment(patientId, practitionerA.Id, At(yesterday, 9), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitionerA.Id, At(twoDaysAgo, 9), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitionerB.Id, At(yesterday, 10), AppointmentStatuses.Completed);
        AddAppointment(patientId, practitionerOther.Id, At(yesterday, 11), AppointmentStatuses.Completed);

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        // facilityA + practitionerA + [yesterday, today] -> 1 (the 2-days-ago row is out)
        var htmlOne = await client.GetStringAsync(
            $"{Url}?facilityId={facilityA}&practitionerId={practitionerA.Id}&from={yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");
        Assert.Contains("id=\"outcomes-total\">1<", htmlOne);

        // facilityA, all practitioners -> 2 (practitionerA + practitionerB)
        var htmlAllA = await client.GetStringAsync(
            $"{Url}?facilityId={facilityA}&from={yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");
        Assert.Contains("id=\"outcomes-total\">2<", htmlAllA);

        // inclusive both ends: [twoDaysAgo, yesterday] for practitionerA -> 2
        var htmlRange = await client.GetStringAsync(
            $"{Url}?facilityId={facilityA}&practitionerId={practitionerA.Id}&from={twoDaysAgo:yyyy-MM-dd}&to={yesterday:yyyy-MM-dd}");
        Assert.Contains("id=\"outcomes-total\">2<", htmlRange);
    }

    // 5. Invalid ranges.
    [Fact]
    public async Task Report_Rejects_FromAfterTo_And_RangesOver366Days()
    {
        var facilityId = AddFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var fromAfterTo = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={Today:yyyy-MM-dd}&to={Today.AddDays(-1):yyyy-MM-dd}");
        Assert.Contains("outcomes-from-error", fromAfterTo);
        Assert.DoesNotContain("id=\"outcomes-total\"", fromAfterTo);

        var tooLong = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={Today.AddDays(-400):yyyy-MM-dd}&to={Today:yyyy-MM-dd}");
        Assert.Contains("outcomes-to-error", tooLong);
        Assert.DoesNotContain("id=\"outcomes-total\"", tooLong);
    }

    // 6. Role access.
    [Fact]
    public async Task Manager_GetsIn_And_OtherRoles_AreRefused()
    {
        var facilityId = AddFacility();

        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"{Url}?facilityId={facilityId}")).StatusCode);

        foreach (var role in new[] { "Patient", "Clinician", "Receptionist", "Admin" })
        {
            var client = await TestUsers.SignedInClientAsync(_factory, role);
            var response = await client.GetAsync($"{Url}?facilityId={facilityId}");
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }

        var anonymous = TestUsers.CreateClient(_factory);
        var loginRedirect = await anonymous.GetAsync($"{Url}?facilityId={facilityId}");
        Assert.Equal(HttpStatusCode.Redirect, loginRedirect.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", loginRedirect.Headers.Location!.PathAndQuery);
    }

    // 7. Privacy: no patient-identifiable markers in the HTML.
    [Fact]
    public async Task Report_ContainsNoPatientIdentifiableFields()
    {
        var facilityId = AddFacility();
        var practitioner = AddPractitioner(facilityId, isActive: true);

        const string markerName = "PRIVATE-PATIENT-NAME";
        const string markerId = "PRIV-99887766";
        const string markerPhone = "PRIVATE-PHONE";
        const string markerReason = "PRIVATE-REASON-TEXT";
        const string markerCancel = "PRIVATE-CANCEL-REASON";

        var userId = "priv-user-" + Suffix();
        var patientId = WithDb(db =>
        {
            db.Users.Add(new ApplicationUser { Id = userId, UserName = "priv." + Suffix(), IsActive = true });
            var patient = new Patient
            {
                FullName = markerName,
                IdType = "National ID",
                IdNumber = markerId,
                DateOfBirth = new DateOnly(1990, 1, 15),
                MobileNumber = markerPhone,
                ApplicationUserId = userId
            };
            db.Patients.Add(patient);
            db.SaveChanges();
            return patient.Id;
        });

        var yesterday = Today.AddDays(-1);
        AddAppointment(patientId, practitioner.Id, At(yesterday, 9), AppointmentStatuses.Cancelled, markerCancel);

        WithDb(db =>
        {
            db.AppointmentRequests.Add(new AppointmentRequest
            {
                TrackingReference = "MCT-PRIV-" + Suffix(),
                Status = AppointmentRequestStatuses.Pending,
                FacilityId = facilityId,
                TargetDate = Today,
                Reason = markerReason,
                PatientId = patientId
            });
            db.SaveChanges();
            return 0;
        });

        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var html = await client.GetStringAsync(
            $"{Url}?facilityId={facilityId}&from={yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");

        Assert.DoesNotContain(markerName, html);
        Assert.DoesNotContain(markerId, html);
        Assert.DoesNotContain(markerPhone, html);
        Assert.DoesNotContain(markerReason, html);
        Assert.DoesNotContain(markerCancel, html);
    }

    // 8. Audit: one ManagerReportViewed per successful page load; none on error/refused.
    [Fact]
    public async Task Report_RecordsOneAuditRow_PerPageLoad()
    {
        var facilityId = AddFacility();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await client.GetAsync($"{Url}?facilityId={facilityId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rows = WithDb(db => db.AuditEntries
            .Where(a => a.Action == AuditAction.ManagerReportViewed
                     && a.Summary.Contains($"facility {facilityId}"))
            .ToList());

        var audit = Assert.Single(rows);
        Assert.Contains("Appointment outcomes", audit.Summary);
        Assert.Null(audit.TargetUserId);
    }

    [Fact]
    public async Task Report_WritesNoAuditRow_OnInvalidRange_OrRefusedRole()
    {
        var facilityId = AddFacility();

        // Invalid range: page shows error, no audit row.
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");
        await manager.GetAsync(
            $"{Url}?facilityId={facilityId}&from={Today:yyyy-MM-dd}&to={Today.AddDays(-1):yyyy-MM-dd}");

        // Refused role: redirect, no audit row.
        var receptionist = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        await receptionist.GetAsync($"{Url}?facilityId={facilityId}");

        var count = WithDb(db => db.AuditEntries.Count(
            a => a.Action == AuditAction.ManagerReportViewed
              && a.Summary.Contains($"facility {facilityId}")));
        Assert.Equal(0, count);
    }

    // --- helpers ---

    private async Task<int> CreatePatientAsync(string name)
    {
        var email = await TestUsers.CreatePatientAsync(_factory, name, "TEST" + Suffix());
        return WithDb(db => db.Patients.Single(p => p.ApplicationUser.Email == email).Id);
    }

    private int AddFacility() => WithDb(db =>
    {
        var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location" };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    });

    private (int Id, string Name) AddPractitioner(int facilityId, bool isActive) => WithDb(db =>
    {
        var practitioner = new Practitioner
        {
            FullName = "Synthetic Practitioner " + Suffix(),
            Specialty = "General",
            FacilityId = facilityId,
            IsActive = isActive
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        return (practitioner.Id, practitioner.FullName);
    });

    private void AddAppointment(int patientId, int practitionerId, DateTime start,
        string status = AppointmentStatuses.Scheduled, string? cancellationReason = null) => WithDb(db =>
    {
        db.Appointments.Add(new Appointment
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status,
            CancellationReason = cancellationReason
        });
        db.SaveChanges();
        return 0;
    });

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = work(db);
        db.SaveChanges();
        return result;
    }
}
