using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Task B3: the clinician records "Attended" / "Did not attend" on My day, and the shared
// status labels on the Daily schedule and the patient's dashboard. All data is synthetic.
public class ClinicianOutcomeTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Clinician";
    private readonly TestAppFactory _factory;

    public ClinicianOutcomeTests(TestAppFactory factory) => _factory = factory;

    private static DateTime ClinicNow => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime;

    // ================= Recording the outcome =================

    [Theory]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    public async Task AfterStartTime_OutcomeIsRecorded_AndAudited(string outcome, string label)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var reason = "Synthetic outcome reason " + Suffix();
        var id = AddAppointment(me.PractitionerId, patient, start, reason: reason);

        var response = await PostOutcomeAsync(me.Client, id, outcome, start);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Clinician?date={start:yyyy-MM-dd}", response.Headers.Location!.OriginalString);
        Assert.Equal(outcome, StatusOf(id));

        var audit = Assert.Single(OutcomeAudits(me.UserId));
        Assert.Equal(patient.UserId, audit.TargetUserId);
        Assert.Equal($"Appointment {id}: {label}", audit.Summary);
        Assert.DoesNotContain(patient.Name, audit.Summary);
        Assert.DoesNotContain(reason, audit.Summary);

        // Back on the day: the message once, the new label, and no more buttons.
        var html = await me.Client.GetStringAsync(response.Headers.Location!.OriginalString);
        Assert.Contains($"Recorded {label} for the {start:HH:mm} appointment.", html);
        Assert.Contains($">{label}</span>", html);
        Assert.DoesNotContain($"id=\"outcome-{id}\"", html);
    }

    [Fact]
    public async Task BeforeStartTime_IsRefused_AndHasNoButtons()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddDays(2);
        var id = AddAppointment(me.PractitionerId, patient, start);

        var html = await me.Client.GetStringAsync(DayPage(start));
        Assert.Contains(patient.Name, html);
        Assert.DoesNotContain($"id=\"outcome-{id}\"", html);

        var response = await PostOutcomeAsync(me.Client, id, AppointmentStatuses.Completed, start);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
        Assert.Empty(OutcomeAudits(me.UserId));
        Assert.Contains("started yet. Record the outcome after its start time.", await me.Client.GetStringAsync(response.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task AnotherPractitionersAppointment_Returns404_AndChangesNothing()
    {
        var me = await LinkedClinicianAsync();
        var other = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var theirs = AddAppointment(other.PractitionerId, patient, start);

        var response = await PostOutcomeAsync(me.Client, theirs, AppointmentStatuses.Completed, start);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(theirs));
        Assert.Empty(OutcomeAudits(me.UserId));
    }

    [Fact]
    public async Task UnknownAppointment_Returns404()
    {
        var me = await LinkedClinicianAsync();

        var response = await PostOutcomeAsync(me.Client, 999999, AppointmentStatuses.Completed, ClinicNow);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnlinkedClinician_Returns404()
    {
        var owner = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(owner.PractitionerId, patient, start);
        var client = await SignInAsync(await TestUsers.CreateAsync(_factory, "Clinician"));

        var response = await PostOutcomeAsync(client, id, AppointmentStatuses.Completed, start);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
    }

    [Fact]
    public async Task CancelledAppointment_IsRefused()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Cancelled);

        var html = await me.Client.GetStringAsync(DayPage(start));
        Assert.DoesNotContain($"id=\"outcome-{id}\"", html);

        var response = await PostOutcomeAsync(me.Client, id, AppointmentStatuses.Completed, start);

        Assert.Equal(AppointmentStatuses.Cancelled, StatusOf(id));
        Assert.Empty(OutcomeAudits(me.UserId));
        Assert.Contains("was cancelled", await me.Client.GetStringAsync(response.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task AlreadyRecorded_IsRefused_AndKeepsTheFirstOutcome()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);
        await PostOutcomeAsync(me.Client, id, AppointmentStatuses.Completed, start);

        var response = await PostOutcomeAsync(me.Client, id, AppointmentStatuses.Missed, start);

        Assert.Equal(AppointmentStatuses.Completed, StatusOf(id));
        Assert.Single(OutcomeAudits(me.UserId));
        Assert.Contains("already been recorded", await me.Client.GetStringAsync(response.Headers.Location!.OriginalString));
    }

    [Theory]
    [InlineData(AppointmentStatuses.Scheduled)]
    [InlineData(AppointmentStatuses.Cancelled)]
    [InlineData("")]
    [InlineData("Attended")]
    public async Task OutcomeOtherThanCompletedOrMissed_IsRefused(string outcome)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);

        await PostOutcomeAsync(me.Client, id, outcome, start);

        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
        Assert.Empty(OutcomeAudits(me.UserId));
    }

    // ================= The buttons =================

    [Fact]
    public async Task StartedScheduledAppointment_HasBothButtons_NamingPatientAndTime_WithAntiForgery()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);

        var html = await me.Client.GetStringAsync(DayPage(start));

        var form = Regex.Match(html, $"<form[^>]*id=\"outcome-{id}\"[\\s\\S]*?</form>").Value;
        Assert.Contains("method=\"post\"", form);
        Assert.Contains($"action=\"/Clinician/RecordOutcome/{id}\"", form);
        Assert.Contains("name=\"__RequestVerificationToken\"", form);
        Assert.Contains($"value=\"{AppointmentStatuses.Completed}\"", form);
        Assert.Contains($"value=\"{AppointmentStatuses.Missed}\"", form);
        Assert.Contains($"Attended<span class=\"visually-hidden\">: {patient.Name} at {start:HH:mm}</span>", form);
        Assert.Contains($"Did not attend<span class=\"visually-hidden\">: {patient.Name} at {start:HH:mm}</span>", form);
    }

    // ================= Who can record =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_CannotRecord(string role)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);
        // A real token from the clinician's page, so only the role check can stop the request.
        var token = TestUsers.AntiforgeryToken(await me.Client.GetStringAsync(DayPage(start)));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.PostAsync($"{Page}/RecordOutcome/{id}", OutcomeForm(token, AppointmentStatuses.Completed, start));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        var response = await client.PostAsync($"{Page}/RecordOutcome/{id}", OutcomeForm(token, AppointmentStatuses.Completed, start));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start);

        var response = await me.Client.PostAsync($"{Page}/RecordOutcome/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["outcome"] = AppointmentStatuses.Completed }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Scheduled, StatusOf(id));
    }

    // ================= Shared labels elsewhere =================

    [Fact]
    public async Task DailySchedule_ShowsAttendedAndDidNotAttend()
    {
        var day = new DateOnly(2030, 3, 4); // a Monday
        var me = await LinkedClinicianAsync();
        AddMondayHours(me.PractitionerId);
        var attended = await AddPatientAsync();
        var missed = await AddPatientAsync();
        AddAppointment(me.PractitionerId, attended, day.ToDateTime(new TimeOnly(8, 0)), AppointmentStatuses.Completed);
        AddAppointment(me.PractitionerId, missed, day.ToDateTime(new TimeOnly(8, 20)), AppointmentStatuses.Missed);
        var reception = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await reception.GetStringAsync($"/Reception/Schedule?date={day:yyyy-MM-dd}");

        Assert.Contains("(Attended)", html);
        Assert.Contains("(Did not attend)", html);
        Assert.DoesNotContain("(Completed)", html);
        Assert.DoesNotContain("(Missed)", html);
    }

    [Fact]
    public async Task PatientDashboard_ShowsPastAppointments_WithSharedLabels()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        AddAppointment(me.PractitionerId, patient, ClinicNow.AddDays(-3), AppointmentStatuses.Completed);
        AddAppointment(me.PractitionerId, patient, ClinicNow.AddDays(-2), AppointmentStatuses.Missed);
        AddAppointment(me.PractitionerId, patient, ClinicNow.AddDays(-1), AppointmentStatuses.Cancelled);
        AddAppointment(me.PractitionerId, patient, ClinicNow.AddHours(-1));   // started, no outcome yet
        var client = await SignInAsync(patient.Email);

        var html = await client.GetStringAsync("/Patient");

        var past = Regex.Match(html, "<table[^>]*id=\"past-table\"[\\s\\S]*?</table>").Value;
        Assert.Contains("<span class=\"status status-ok\"><span>Attended</span></span>", past);
        Assert.Contains("<span class=\"status status-bad\"><span>Did not attend</span></span>", past);
        Assert.Contains("<span class=\"status status-off\"><span>Cancelled</span></span>", past);
        Assert.Contains("<span class=\"status status-wait\"><span>Awaiting outcome</span></span>", past);
        Assert.DoesNotContain("Completed", past);
        Assert.DoesNotContain("Missed", past);
        Assert.DoesNotContain("Scheduled", past);
        // Newest first.
        Assert.True(past.IndexOf("Awaiting outcome") < past.IndexOf("Cancelled"));
        Assert.True(past.IndexOf("Cancelled") < past.IndexOf("Did not attend"));
        Assert.True(past.IndexOf("Did not attend") < past.IndexOf("<span>Attended</span>"));
    }

    [Fact]
    public async Task PatientDashboard_PastAppointments_AreOnlyTheirOwn()
    {
        var me = await LinkedClinicianAsync();
        var mine = await AddPatientAsync();
        var theirs = await AddPatientAsync();
        AddAppointment(me.PractitionerId, mine, ClinicNow.AddDays(-1), AppointmentStatuses.Completed);
        var otherPractitioner = await LinkedClinicianAsync();
        AddAppointment(otherPractitioner.PractitionerId, theirs, ClinicNow.AddDays(-1), AppointmentStatuses.Missed);
        var client = await SignInAsync(mine.Email);

        var html = await client.GetStringAsync("/Patient");

        var past = Regex.Match(html, "<table[^>]*id=\"past-table\"[\\s\\S]*?</table>").Value;
        Assert.Contains(me.PractitionerName, past);
        Assert.DoesNotContain(otherPractitioner.PractitionerName, past);
    }

    [Theory]
    [InlineData(AppointmentStatuses.Scheduled, "Scheduled")]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    [InlineData(AppointmentStatuses.Cancelled, "Cancelled")]
    public void SharedLabel_GivesThePeopleWording(string status, string expected)
    {
        Assert.Equal(expected, AppointmentStatuses.Label(status));
    }

    [Theory]
    [InlineData(AppointmentStatuses.Scheduled, "Awaiting outcome")]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    [InlineData(AppointmentStatuses.Cancelled, "Cancelled")]
    public void PatientPastLabel_SaysAwaitingOutcome_OnlyForScheduled(string status, string expected)
    {
        Assert.Equal(expected, PatientDashboardService.PastStatusLabel(status));
    }

    // ================= Dashboard date chip (clinic time) =================

    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public async Task ClinicianDashboardDate_UsesClinicTime_NotUtc()
    {
        // 23:30 UTC on the 13th is already 01:30 on the 14th in clinic time (UTC+2).
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var clock = new ClinicTime(new FixedTime(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero)));

        var model = await new StaffDashboardService(db, clock).GetClinicianAsync();

        Assert.Equal(new DateOnly(2026, 12, 14), model.Today);
    }

    [Fact]
    public async Task ClinicianDashboardDateChip_MatchesMyDay()
    {
        var me = await LinkedClinicianAsync();

        var html = await me.Client.GetStringAsync(Page);

        var today = DateOnly.FromDateTime(ClinicNow).ToString("yyyy-MM-dd");
        Assert.Matches(new Regex($"class=\"chip chip-soft\">\\s*<time datetime=\"{today}\""), html);
        Assert.Contains($"value=\"{today}\"", html);   // My day's date picker
    }

    // ================= Helpers =================

    private sealed record Clinician(HttpClient Client, string UserId, int PractitionerId, string PractitionerName);
    private sealed record PatientInfo(int Id, string Name, string Email, string UserId);

    private static string DayPage(DateTime start) => $"{Page}?date={start:yyyy-MM-dd}";
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private string UserId(string email) => WithDb(db => db.Users.Single(u => u.Email == email).Id);

    private string StatusOf(int appointmentId) =>
        WithDb(db => db.Appointments.AsNoTracking().Single(a => a.Id == appointmentId).Status);

    private List<AuditEntry> OutcomeAudits(string actorUserId) =>
        WithDb(db => db.AuditEntries
            .Where(a => a.ActorUserId == actorUserId && a.Action == AuditAction.AppointmentOutcomeRecorded)
            .OrderBy(a => a.Id).ToList());

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = TestUsers.CreateClient(_factory);
        var response = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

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
        var (id, userId) = WithDb(db =>
        {
            var p = db.Patients.Single(x => x.ApplicationUser.Email == email);
            return (p.Id, p.ApplicationUserId);
        });
        return new PatientInfo(id, name, email, userId);
    }

    private int AddAppointment(int practitionerId, PatientInfo patient, DateTime start,
        string status = AppointmentStatuses.Scheduled, string? reason = "Synthetic reason") => WithDb(db =>
    {
        var facilityId = db.Practitioners.Single(p => p.Id == practitionerId).FacilityId;
        var request = new AppointmentRequest
        {
            TrackingReference = "MCT-TEST-" + Suffix(),
            Status = AppointmentRequestStatuses.Confirmed,
            FacilityId = facilityId,
            TargetDate = DateOnly.FromDateTime(start),
            Reason = reason ?? "",
            PatientId = patient.Id
        };
        db.AppointmentRequests.Add(request);
        db.SaveChanges();
        var appointment = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status,
            AppointmentRequestId = request.Id
        };
        db.Appointments.Add(appointment);
        db.SaveChanges();
        return appointment.Id;
    });

    private void AddMondayHours(int practitionerId) => WithDb(db =>
    {
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitionerId,
            DayOfWeek = DayOfWeek.Monday,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(10),
            SlotLengthMinutes = 20
        });
        return db.SaveChanges();
    });

    private static async Task<HttpResponseMessage> PostOutcomeAsync(HttpClient client, int appointmentId, string outcome, DateTime start)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(DayPage(start)));
        return await client.PostAsync($"{Page}/RecordOutcome/{appointmentId}", OutcomeForm(token, outcome, start));
    }

    private static FormUrlEncodedContent OutcomeForm(string token, string outcome, DateTime start) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["outcome"] = outcome,
            ["date"] = start.ToString("yyyy-MM-dd")
        });
}
