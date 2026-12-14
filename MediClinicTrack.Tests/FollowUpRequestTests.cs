using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Tasks C1-C2: a clinician requests a follow-up on an attended appointment from My day, and
// sees their own open and booked follow-ups on the dashboard. All data is synthetic.
public class FollowUpRequestTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Clinician";
    private readonly TestAppFactory _factory;

    public FollowUpRequestTests(TestAppFactory factory) => _factory = factory;

    private static DateTime ClinicNow => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime;
    private static DateOnly ClinicToday => DateOnly.FromDateTime(ClinicNow);

    // ================= Requesting =================

    [Fact]
    public async Task OnAttendedAppointment_FollowUpIsSaved_Audited_AndShownOnMyDay()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-2);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var dueBy = ClinicToday.AddDays(14);
        var note = "Synthetic note: book a morning slot " + Suffix();

        var response = await PostFollowUpAsync(me.Client, id, dueBy.ToString("yyyy-MM-dd"), note, start);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Clinician?date={start:yyyy-MM-dd}", response.Headers.Location!.OriginalString);

        var followUp = Assert.Single(FollowUpsFor(id));
        Assert.Equal(FollowUpStatuses.Open, followUp.Status);
        Assert.Equal(dueBy, followUp.DueBy);
        Assert.Equal(note, followUp.Note);
        Assert.Equal(me.UserId, followUp.CreatedByUserId);
        Assert.Null(followUp.BookedAppointmentId);

        var audit = Assert.Single(FollowUpAudits(me.UserId));
        Assert.Equal(patient.UserId, audit.TargetUserId);
        Assert.Equal($"Appointment {id}: follow-up due by {dueBy:yyyy-MM-dd}", audit.Summary);
        Assert.DoesNotContain(note, audit.Summary);
        Assert.DoesNotContain("morning", audit.Summary);
        Assert.DoesNotContain(patient.Name, audit.Summary);
        Assert.Equal("Follow-up requested", AuditService.Label(audit.Action));

        // Back on the day: the message, "Follow-up requested, due <date>", and no more form.
        var html = await me.Client.GetStringAsync(response.Headers.Location!.OriginalString);
        Assert.Contains($"Follow-up requested for the {start:HH:mm} appointment, due", html);
        var done = Regex.Match(html, $"<p[^>]*id=\"followup-requested-{id}\"[\\s\\S]*?</p>").Value;
        Assert.Contains("Follow-up requested, due", done);
        Assert.Contains($"datetime=\"{dueBy:yyyy-MM-dd}\"", done);
        Assert.DoesNotContain($"id=\"followup-{id}\"", html);
        // My day never shows the note itself.
        Assert.DoesNotContain(note, html);
    }

    [Fact]
    public async Task DueByToday_AndNoNote_AreAccepted_AndAnEmptyNoteIsStoredAsNone()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);

        await PostFollowUpAsync(me.Client, id, ClinicToday.ToString("yyyy-MM-dd"), "   ", start);

        var followUp = Assert.Single(FollowUpsFor(id));
        Assert.Equal(ClinicToday, followUp.DueBy);
        Assert.Null(followUp.Note);
    }

    [Fact]
    public async Task NoteOfExactly200Characters_IsAccepted()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var note = new string('n', 200);

        await PostFollowUpAsync(me.Client, id, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), note, start);

        Assert.Equal(note, Assert.Single(FollowUpsFor(id)).Note);
    }

    [Theory]
    [InlineData(AppointmentStatuses.Missed)]
    [InlineData(AppointmentStatuses.Scheduled)]
    [InlineData(AppointmentStatuses.Cancelled)]
    public async Task NotAttended_IsRefused_AndHasNoForm(string status)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, status);

        var page = await me.Client.GetStringAsync(DayPage(start));
        Assert.DoesNotContain($"id=\"followup-{id}\"", page);

        var response = await PostFollowUpAsync(me.Client, id, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, start);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(FollowUpsFor(id));
        Assert.Empty(FollowUpAudits(me.UserId));
        Assert.Contains("can only be requested for an appointment marked Attended",
            await me.Client.GetStringAsync(response.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task SecondRequest_IsRefused_AndKeepsTheFirst()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var first = ClinicToday.AddDays(7);
        await PostFollowUpAsync(me.Client, id, first.ToString("yyyy-MM-dd"), null, start);

        var response = await PostFollowUpAsync(me.Client, id, ClinicToday.AddDays(30).ToString("yyyy-MM-dd"), null, start);

        Assert.Equal(first, Assert.Single(FollowUpsFor(id)).DueBy);
        Assert.Single(FollowUpAudits(me.UserId));
        Assert.Contains("already been requested",
            await me.Client.GetStringAsync(response.Headers.Location!.OriginalString));
    }

    [Fact]
    public async Task PastDueBy_IsRefused_WithTheErrorNextToTheField_AndKeepsWhatWasTyped()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var note = "Synthetic typed note " + Suffix();

        var response = await PostFollowUpAsync(me.Client, id, ClinicToday.AddDays(-1).ToString("yyyy-MM-dd"), note, start);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(FollowUpsFor(id));
        Assert.Empty(FollowUpAudits(me.UserId));

        var form = FormOf(await response.Content.ReadAsStringAsync(), id);
        Assert.Contains(FollowUpService.DueByPastMessage, WebUtility.HtmlDecode(form));
        Assert.Matches($"id=\"followup-due-{id}\"[^>]*aria-invalid=\"true\"", form);
        Assert.Matches($"aria-describedby=\"followup-due-{id}-error\"", form);
        Assert.Contains($"id=\"followup-due-{id}-error\"", form);
        Assert.Contains(note, form);   // the clinician's typing is kept
    }

    [Fact]
    public async Task NoteOf201Characters_IsRefused_WithTheErrorNextToTheField()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);

        var response = await PostFollowUpAsync(me.Client, id, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), new string('n', 201), start);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(FollowUpsFor(id));
        Assert.Empty(FollowUpAudits(me.UserId));
        var form = FormOf(await response.Content.ReadAsStringAsync(), id);
        Assert.Contains(FollowUpService.NoteTooLongMessage, form);
        Assert.Contains($"id=\"followup-note-{id}-error\"", form);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-date")]
    [InlineData("14/12/2026")]
    public async Task MissingOrUnreadableDueBy_IsRefused(string dueBy)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);

        var response = await PostFollowUpAsync(me.Client, id, dueBy, null, start);

        Assert.Empty(FollowUpsFor(id));
        Assert.Contains(FollowUpService.DueByMissingMessage, FormOf(await response.Content.ReadAsStringAsync(), id));
    }

    [Fact]
    public async Task AnotherCliniciansAppointment_Returns404_AndChangesNothing()
    {
        var me = await LinkedClinicianAsync();
        var other = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var theirs = AddAppointment(other.PractitionerId, patient, start, AppointmentStatuses.Completed);

        var response = await PostFollowUpAsync(me.Client, theirs, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, start);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(FollowUpsFor(theirs));
        Assert.Empty(FollowUpAudits(me.UserId));
    }

    [Fact]
    public async Task UnknownAppointment_Returns404()
    {
        var me = await LinkedClinicianAsync();

        var response = await PostFollowUpAsync(me.Client, 999999, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, ClinicNow);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnlinkedClinician_Returns404()
    {
        var owner = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(owner.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var client = await SignInAsync(await TestUsers.CreateAsync(_factory, "Clinician"));

        var response = await PostFollowUpAsync(client, id, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, start);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(FollowUpsFor(id));
    }

    // ================= The form =================

    [Fact]
    public async Task AttendedAppointment_HasTheForm_WithLabels_AndAntiForgery()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);

        var form = FormOf(await me.Client.GetStringAsync(DayPage(start)), id);

        Assert.Contains("method=\"post\"", form);
        Assert.Contains($"action=\"/Clinician/RequestFollowUp/{id}\"", form);
        Assert.Contains("name=\"__RequestVerificationToken\"", form);
        Assert.Contains($"<label for=\"followup-due-{id}\"", form);
        Assert.Contains($"<label for=\"followup-note-{id}\"", form);
        Assert.Contains("Note for reception, not clinical", form);
        Assert.Matches($"id=\"followup-due-{id}\"[^>]*type=\"date\"[^>]*required", form);
        Assert.Contains($"min=\"{ClinicToday:yyyy-MM-dd}\"", form);
        Assert.Contains("maxlength=\"200\"", form);
        Assert.Contains($"Request follow-up<span class=\"visually-hidden\">: {patient.Name} at {start:HH:mm}</span>", form);
    }

    // ================= Who can request =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_CannotRequest(string role)
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        // A real token from the clinician's page, so only the role check can stop the request.
        var token = TestUsers.AntiforgeryToken(await me.Client.GetStringAsync(DayPage(start)));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.PostAsync($"{Page}/RequestFollowUp/{id}",
            FollowUpForm(token, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, start));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        Assert.Empty(FollowUpsFor(id));
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        var response = await client.PostAsync($"{Page}/RequestFollowUp/{id}",
            FollowUpForm(token, ClinicToday.AddDays(7).ToString("yyyy-MM-dd"), null, start));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        Assert.Empty(FollowUpsFor(id));
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var me = await LinkedClinicianAsync();
        var patient = await AddPatientAsync();
        var start = ClinicNow.AddHours(-1);
        var id = AddAppointment(me.PractitionerId, patient, start, AppointmentStatuses.Completed);

        var response = await me.Client.PostAsync($"{Page}/RequestFollowUp/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["dueBy"] = ClinicToday.AddDays(7).ToString("yyyy-MM-dd") }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(FollowUpsFor(id));
    }

    // ================= Dashboard panel =================

    [Fact]
    public async Task Dashboard_ListsOwnOpenAndBookedFollowUps_OverdueFirst()
    {
        var me = await LinkedClinicianAsync();
        var other = await LinkedClinicianAsync();
        var overdue = await AddPatientAsync();
        var booked = await AddPatientAsync();
        var upcoming = await AddPatientAsync();
        var closed = await AddPatientAsync();
        var notMine = await AddPatientAsync();
        var past = ClinicNow.AddDays(-10);

        AddFollowUp(AddAppointment(me.PractitionerId, upcoming, past.AddHours(1), AppointmentStatuses.Completed), me.UserId, ClinicToday.AddDays(5), FollowUpStatuses.Open);
        AddFollowUp(AddAppointment(me.PractitionerId, booked, past.AddHours(2), AppointmentStatuses.Completed), me.UserId, ClinicToday.AddDays(-3), FollowUpStatuses.Booked);
        AddFollowUp(AddAppointment(me.PractitionerId, overdue, past.AddHours(3), AppointmentStatuses.Completed), me.UserId, ClinicToday.AddDays(-1), FollowUpStatuses.Open);
        AddFollowUp(AddAppointment(me.PractitionerId, closed, past.AddHours(4), AppointmentStatuses.Completed), me.UserId, ClinicToday.AddDays(1), FollowUpStatuses.Closed);
        AddFollowUp(AddAppointment(other.PractitionerId, notMine, past.AddHours(5), AppointmentStatuses.Completed), other.UserId, ClinicToday.AddDays(2), FollowUpStatuses.Open);

        var html = await me.Client.GetStringAsync(Page);
        var panel = Regex.Match(html, "<div class=\"dash-panel\" id=\"my-followups\"[\\s\\S]*?</ul>").Value;

        Assert.DoesNotContain(closed.Name, panel);
        Assert.DoesNotContain(notMine.Name, panel);
        // Overdue (open, past due) first, then by due-by date.
        Assert.True(panel.IndexOf(overdue.Name) >= 0 && panel.IndexOf(overdue.Name) < panel.IndexOf(booked.Name));
        Assert.True(panel.IndexOf(booked.Name) < panel.IndexOf(upcoming.Name));
        // "Overdue" in words, only on the open one past its date (a booked one isn't overdue).
        Assert.Single(Regex.Matches(panel, ">Overdue<"));
        var overdueRow = Regex.Match(panel, $"<li[^>]*>\\s*<div class=\"fw-semibold\">{overdue.Name}</div>[\\s\\S]*?</li>").Value;
        Assert.Contains(">Overdue<", overdueRow);
        Assert.Contains($">{FollowUpStatuses.Booked}<", panel);
        Assert.Contains($"datetime=\"{ClinicToday.AddDays(5):yyyy-MM-dd}\"", panel);
    }

    [Fact]
    public async Task Dashboard_WithNoFollowUps_SaysSo()
    {
        var me = await LinkedClinicianAsync();

        var html = await me.Client.GetStringAsync(Page);

        Assert.Contains("No open or booked follow-ups.", html);
    }

    // ================= Clinic time (service level) =================

    private sealed class FixedTime(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public async Task DueBy_IsCheckedAgainstTheClinicDate_NotUtc()
    {
        // 23:30 UTC on the 13th is already the 14th in clinic time (UTC+2), so the 13th is past.
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Users.AddRange(
            new ApplicationUser { Id = "clinician-1", UserName = "synthetic.clinician" },
            new ApplicationUser { Id = "patient-1", UserName = "synthetic.patient" });
        db.Facilities.Add(new Facility { Id = 1, Name = "Synthetic Clinic", Location = "Test Town" });
        db.Practitioners.Add(new Practitioner { Id = 1, FullName = "Synthetic Practitioner", Specialty = "General", FacilityId = 1, ApplicationUserId = "clinician-1" });
        db.Patients.Add(new Patient { Id = 1, FullName = "Synthetic Patient", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "patient-1" });
        db.Appointments.Add(new Appointment { Id = 1, PatientId = 1, PractitionerId = 1, StartTime = new DateTime(2026, 12, 13, 9, 0, 0), EndTime = new DateTime(2026, 12, 13, 9, 20, 0), Status = AppointmentStatuses.Completed });
        await db.SaveChangesAsync();
        var service = new FollowUpService(db, new ClinicTime(new FixedTime(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero))), new AuditService(db));

        var yesterday = await service.RequestAsync(1, "2026-12-13", null, "clinician-1");
        var today = await service.RequestAsync(1, "2026-12-14", null, "clinician-1");

        Assert.Equal(FollowUpRequestKind.Invalid, yesterday.Kind);
        Assert.Equal(FollowUpService.DueByPastMessage, yesterday.DueByError);
        Assert.Equal(FollowUpRequestKind.Requested, today.Kind);
        Assert.Equal(new DateOnly(2026, 12, 14), (await db.FollowUps.SingleAsync()).DueBy);
    }

    [Theory]
    [InlineData("  keep me  ", "keep me")]
    [InlineData("line one\r\nline two", "line one\nline two")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void CleanNote_TrimsAndCountsLineBreaksOnce(string? typed, string? stored)
    {
        Assert.Equal(stored, FollowUpService.CleanNote(typed));
    }

    // ================= Helpers =================

    private sealed record Clinician(HttpClient Client, string UserId, int PractitionerId, string PractitionerName);
    private sealed record PatientInfo(int Id, string Name, string Email, string UserId);

    private static string DayPage(DateTime start) => $"{Page}?date={start:yyyy-MM-dd}";
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string FormOf(string html, int appointmentId) =>
        Regex.Match(html, $"<form[^>]*id=\"followup-{appointmentId}\"[\\s\\S]*?</form>").Value;

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private string UserId(string email) => WithDb(db => db.Users.Single(u => u.Email == email).Id);

    private List<FollowUp> FollowUpsFor(int appointmentId) =>
        WithDb(db => db.FollowUps.AsNoTracking().Where(f => f.AppointmentId == appointmentId).ToList());

    private List<AuditEntry> FollowUpAudits(string actorUserId) =>
        WithDb(db => db.AuditEntries
            .Where(a => a.ActorUserId == actorUserId && a.Action == AuditAction.FollowUpRequested)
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

    private int AddAppointment(int practitionerId, PatientInfo patient, DateTime start, string status) => WithDb(db =>
    {
        var appointment = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status
        };
        db.Appointments.Add(appointment);
        db.SaveChanges();
        return appointment.Id;
    });

    private void AddFollowUp(int appointmentId, string createdBy, DateOnly dueBy, string status) => WithDb(db =>
    {
        db.FollowUps.Add(new FollowUp
        {
            AppointmentId = appointmentId,
            DueBy = dueBy,
            Status = status,
            CreatedByUserId = createdBy
        });
        return db.SaveChanges();
    });

    // The token comes from the day page (every page has one, even when the form isn't shown).
    private static async Task<HttpResponseMessage> PostFollowUpAsync(HttpClient client, int appointmentId,
        string dueBy, string? note, DateTime start)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(DayPage(start)));
        return await client.PostAsync($"{Page}/RequestFollowUp/{appointmentId}", FollowUpForm(token, dueBy, note, start));
    }

    private static FormUrlEncodedContent FollowUpForm(string token, string dueBy, string? note, DateTime start)
    {
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["dueBy"] = dueBy,
            ["date"] = start.ToString("yyyy-MM-dd")
        };
        if (note != null)
            fields["note"] = note;
        return new(fields);
    }
}
