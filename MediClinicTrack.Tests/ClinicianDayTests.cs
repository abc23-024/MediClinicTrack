using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Task B2: "My day" on the Clinician dashboard (/Clinician). All names, reasons and
// accounts below are synthetic.
public class ClinicianDayTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Clinician";
    private static readonly DateOnly Day = new(2030, 3, 4);
    private readonly TestAppFactory _factory;

    public ClinicianDayTests(TestAppFactory factory) => _factory = factory;

    // ================= What the clinician sees =================

    [Fact]
    public async Task ShowsOwnAppointments_WithTimeNameStatusAndReason()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var reason = "Synthetic reason " + Suffix();
        AddAppointment(me.PractitionerId, patient, At(Day, 9, 0), reason: reason);

        var html = await me.Client.GetStringAsync(DayPage(Day));

        Assert.Contains(patient.Name, html);
        Assert.Contains(reason, html);
        Assert.Contains("09:00", html);
        Assert.Contains("09:20", html);
        Assert.Contains(">Scheduled</span>", html);
        Assert.Contains("My appointments", html);
    }

    [Fact]
    public async Task AnotherPractitionersAppointments_AreHidden()
    {
        var me = await LinkedClinicianAsync();
        var other = await LinkedClinicianAsync();
        var mine = await AddPatientAsync();
        var theirs = await AddPatientAsync();
        var theirReason = "Synthetic private reason " + Suffix();
        AddAppointment(me.PractitionerId, mine, At(Day, 9, 0), reason: "Synthetic mine " + Suffix());
        AddAppointment(other.PractitionerId, theirs, At(Day, 9, 0), reason: theirReason);

        var html = await me.Client.GetStringAsync(DayPage(Day));

        Assert.Contains(mine.Name, html);
        Assert.DoesNotContain(theirs.Name, html);
        Assert.DoesNotContain(theirReason, html);
    }

    [Fact]
    public async Task NoLinkedRequest_ShowsNotRecorded()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        AddAppointment(me.PractitionerId, patient, At(Day, 9, 0), reason: null);

        var html = await me.Client.GetStringAsync(DayPage(Day));

        Assert.Contains(patient.Name, html);
        Assert.Contains("Not recorded", html);
    }

    [Fact]
    public async Task EarliestFirst_CancelledAfterTheOthers_WithSharedLabels()
    {
        var me = await LinkedClinicianAsync();
        var cancelled = await AddPatientAsync();
        var attended = await AddPatientAsync();
        var missed = await AddPatientAsync();
        var scheduled = await AddPatientAsync();
        AddAppointment(me.PractitionerId, cancelled, At(Day, 8, 0), AppointmentStatuses.Cancelled);
        AddAppointment(me.PractitionerId, attended, At(Day, 8, 20), AppointmentStatuses.Completed);
        AddAppointment(me.PractitionerId, missed, At(Day, 8, 40), AppointmentStatuses.Missed);
        AddAppointment(me.PractitionerId, scheduled, At(Day, 10, 0));

        var html = await me.Client.GetStringAsync(DayPage(Day));

        var order = new[] { attended, missed, scheduled, cancelled }.Select(p => html.IndexOf(p.Name)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.OrderBy(i => i), order);
        Assert.Contains(">Attended</span>", html);
        Assert.Contains(">Did not attend</span>", html);
        Assert.Contains(">Cancelled</span>", html);
        Assert.DoesNotContain(">Completed</span>", html);
        Assert.DoesNotContain(">Missed</span>", html);
    }

    [Fact]
    public async Task UnlinkedAccount_GetsPlainMessage_AndNoAuditRow()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        var client = await SignInAsync(email);

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Your account isn't linked to a practitioner yet. Ask a clinic manager to link it.", html);
        Assert.DoesNotContain("id=\"my-day-date\"", html);
        Assert.Empty(AuditRows(UserId(email)));
    }

    // ================= The date picker =================

    [Fact]
    public async Task DatePicker_ChangesTheDay()
    {
        var me = await LinkedClinicianAsync();
        var first = await AddPatientAsync();
        var second = await AddPatientAsync();
        AddAppointment(me.PractitionerId, first, At(Day, 9, 0));
        AddAppointment(me.PractitionerId, second, At(Day.AddDays(1), 9, 0));

        var dayOne = await me.Client.GetStringAsync(DayPage(Day));
        var dayTwo = await me.Client.GetStringAsync(DayPage(Day.AddDays(1)));

        Assert.Contains(first.Name, dayOne);
        Assert.DoesNotContain(second.Name, dayOne);
        Assert.Contains(second.Name, dayTwo);
        Assert.DoesNotContain(first.Name, dayTwo);
        Assert.Contains("<label for=\"my-day-date\"", dayOne);
        Assert.Contains($"value=\"{Day:yyyy-MM-dd}\"", dayOne);
        Assert.Contains($"date={Day.AddDays(1):yyyy-MM-dd}", dayOne);   // "Next day" link
    }

    [Theory]
    [InlineData("")]
    [InlineData("?date=not-a-date")]
    public async Task NoOrBadDate_ShowsTodayInClinicTime(string query)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        AddAppointment(me.PractitionerId, patient, At(today, 12, 0));

        var html = await me.Client.GetStringAsync(Page + query);

        Assert.Contains(patient.Name, html);
        Assert.Contains("My appointments today", html);
        Assert.Contains($"value=\"{today:yyyy-MM-dd}\"", html);
    }

    // ================= Audit =================

    [Fact]
    public async Task OpeningTheDay_WritesOneAuditRow_WithTheDateOnly()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var reason = "Synthetic audit reason " + Suffix();
        AddAppointment(me.PractitionerId, patient, At(Day, 9, 0), reason: reason);

        await me.Client.GetStringAsync(DayPage(Day));

        var audit = Assert.Single(AuditRows(me.UserId));
        Assert.Equal(AuditAction.ClinicianDayViewed, audit.Action);
        Assert.Null(audit.TargetUserId);
        Assert.Contains(Day.ToString("yyyy-MM-dd"), audit.Summary);
        Assert.DoesNotContain(reason, audit.Summary);
        Assert.DoesNotContain(patient.Name, audit.Summary);
        Assert.DoesNotContain(me.PractitionerName, audit.Summary);

        await me.Client.GetStringAsync(DayPage(Day));
        Assert.Equal(2, AuditRows(me.UserId).Count);   // one row per page load
    }

    // ================= Who can open it =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(DayPage(Day));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(DayPage(Day));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Page_IsNotCached()
    {
        var me = await LinkedClinicianAsync();

        var response = await me.Client.GetAsync(DayPage(Day));

        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    // ================= Helpers =================

    private sealed record Clinician(HttpClient Client, string UserId, int PractitionerId, string PractitionerName);
    private sealed record PatientInfo(int Id, string Name);

    private static string DayPage(DateOnly date) => $"{Page}?date={date:yyyy-MM-dd}";
    private static DateTime At(DateOnly date, int hour, int minute) => date.ToDateTime(new TimeOnly(hour, minute));
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private string UserId(string email) => WithDb(db => db.Users.Single(u => u.Email == email).Id);

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = TestUsers.CreateClient(_factory);
        var response = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    // A Clinician account linked to a new practitioner at a new facility, signed in.
    private async Task<Clinician> LinkedClinicianAsync()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        var userId = UserId(email);
        var (practitionerId, name) = WithDb(db =>
        {
            var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location", IsActive = true };
            db.Facilities.Add(facility);
            db.SaveChanges();
            var practitioner = new Practitioner
            {
                FullName = "Synthetic Practitioner " + Suffix(),
                Specialty = "General practice",
                FacilityId = facility.Id,
                IsActive = true,
                ApplicationUserId = userId
            };
            db.Practitioners.Add(practitioner);
            db.SaveChanges();
            return (practitioner.Id, practitioner.FullName);
        });
        return new Clinician(await SignInAsync(email), userId, practitionerId, name);
    }

    private async Task<PatientInfo> AddPatientAsync()
    {
        var name = "Synthetic Patient " + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, name, "TEST" + Suffix());
        return new PatientInfo(WithDb(db => db.Patients.Single(p => p.ApplicationUser.Email == email).Id), name);
    }

    // An appointment, linked to a confirmed request holding the reason (null = no linked request).
    private void AddAppointment(int practitionerId, PatientInfo patient, DateTime start,
        string status = AppointmentStatuses.Scheduled, string? reason = "Synthetic reason")
    {
        WithDb(db =>
        {
            var facilityId = db.Practitioners.Single(p => p.Id == practitionerId).FacilityId;
            AppointmentRequest? request = null;
            if (reason != null)
            {
                request = new AppointmentRequest
                {
                    TrackingReference = "MCT-TEST-" + Suffix(),
                    Status = AppointmentRequestStatuses.Confirmed,
                    FacilityId = facilityId,
                    TargetDate = DateOnly.FromDateTime(start),
                    Reason = reason,
                    PatientId = patient.Id
                };
                db.AppointmentRequests.Add(request);
                db.SaveChanges();
            }
            db.Appointments.Add(new Appointment
            {
                PatientId = patient.Id,
                PractitionerId = practitionerId,
                StartTime = start,
                EndTime = start.AddMinutes(20),
                Status = status,
                AppointmentRequestId = request?.Id
            });
            return db.SaveChanges();
        });
    }

    private List<AuditEntry> AuditRows(string actorUserId) =>
        WithDb(db => db.AuditEntries
            .Where(a => a.ActorUserId == actorUserId && a.Action == AuditAction.ClinicianDayViewed)
            .OrderBy(a => a.Id).ToList());
}
