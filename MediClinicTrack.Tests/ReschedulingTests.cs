using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Tasks A4/A5: reception moves a scheduled appointment to a free slot. All data is synthetic.
public class ReschedulingTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    // A Monday far in the future, so every slot on it is bookable.
    private static readonly DateOnly Day = new(2030, 3, 4);
    // A Monday in the past, for appointments that have already happened.
    private static readonly DateOnly PastDay = new(2025, 3, 3);

    public ReschedulingTests(TestAppFactory factory) => _factory = factory;

    private static string Page(int appointmentId) => $"/Reception/Appointments/{appointmentId}/Reschedule";
    private static DateTime At(int hour, int minute) => Day.ToDateTime(new TimeOnly(hour, minute));
    private static string Slot(int hour, int minute) => At(hour, minute).ToString("yyyy-MM-ddTHH:mm");

    // ================= The page =================

    [Fact]
    public async Task Page_ShowsTheAppointment_DefaultsToSamePractitionerAndDay_SameFacilityOnly()
    {
        var s = Scenario();
        var colleague = AddPractitioner(s.FacilityId);
        var inactive = AddPractitioner(s.FacilityId, isActive: false);
        var elsewhere = AddPractitioner(AddFacility());
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        var response = await client.GetAsync(Page(id));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains(patient.Name, html);
        Assert.Contains(s.PractitionerName, html);
        Assert.Contains($"datetime=\"{Slot(9, 0)}\"", html);
        Assert.Contains("id=\"current-status\">Scheduled<", html);
        Assert.Matches($"<option value=\"{s.PractitionerId}\" selected=\"selected\">", html);
        Assert.Contains($"<option value=\"{colleague.Id}\">", html);
        Assert.DoesNotContain($"<option value=\"{inactive.Id}\"", html);
        Assert.DoesNotContain($"<option value=\"{elsewhere.Id}\"", html);
        Assert.Matches($"id=\"reschedule-date\"[^>]*value=\"{Day:yyyy-MM-dd}\"", html);
        Assert.Contains($"value=\"{Slot(8, 0)}\"", html);
        Assert.DoesNotContain($"value=\"{Slot(9, 0)}\"", html);   // its own slot is not free
        Assert.Contains("<label for=\"reschedule-practitioner\"", html);
        Assert.Contains("<label for=\"reschedule-date\"", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
    }

    [Fact]
    public async Task Page_UsesTheStaffLayout_WithoutInlineStyles()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        var html = await client.GetStringAsync(Page(id));

        Assert.Contains("id=\"app-sidebar\"", html);
        Assert.Contains("aria-label=\"Main navigation\"", html);
        var main = html[html.IndexOf("Reschedule appointment</h1>", StringComparison.Ordinal)..];
        Assert.DoesNotContain("style=\"", main);
    }

    [Fact]
    public async Task UnknownAppointment_Returns404()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(id)));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Page(999999))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync(Page(999999), Form(s.PractitionerId, Slot(8, 0), token))).StatusCode);
    }

    // ================= Audit of viewing the page (review fix) =================

    [Fact]
    public async Task Get_WritesOneViewRow_TargetingThePatient_IdsOnly()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        const string reason = "Synthetic reason that must stay private";
        var requestId = AddConfirmedRequest(patient.Id, s.FacilityId, reason);
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0), requestId: requestId);
        var (client, userId) = await ReceptionistAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Page(id))).StatusCode);

        var row = Assert.Single(ViewRows(patient.UserId));
        Assert.Equal(userId, row.ActorUserId);
        Assert.Equal($"Appointment {id} reschedule page opened", row.Summary);
        Assert.DoesNotContain(patient.Name, row.Summary);
        Assert.DoesNotContain(s.PractitionerName, row.Summary);
        Assert.DoesNotContain(reason, row.Summary);
        Assert.DoesNotContain("09:00", row.Summary);
        Assert.Equal("Reschedule page viewed", AuditService.Label(AuditAction.RescheduleViewed));
    }

    [Fact]
    public async Task PostToATakenSlot_ShowsThePageAgain_AndWritesOneViewRow()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var someoneElse = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        AddAppointment(someoneElse.Id, s.PractitionerId, At(8, 40));
        var (client, userId) = await ReceptionistAsync();
        // The token comes from a DIFFERENT appointment's page, so the only row for this
        // patient can come from the POST showing the page again.
        var token = await TokenFromOtherAppointmentAsync(client, s);

        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 40), token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"reschedule-error\"", await response.Content.ReadAsStringAsync());
        var row = Assert.Single(ViewRows(patient.UserId));
        Assert.Equal(userId, row.ActorUserId);
        Assert.Equal($"Appointment {id} reschedule page opened", row.Summary);
    }

    [Fact]
    public async Task RefusedPost_ShowsThePageAgain_AndWritesOneViewRow()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0), AppointmentStatuses.Cancelled);
        var (client, _) = await ReceptionistAsync();
        var token = await TokenFromOtherAppointmentAsync(client, s);

        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), token));

        Assert.Contains("id=\"reschedule-refused\"", await response.Content.ReadAsStringAsync());
        Assert.Single(ViewRows(patient.UserId));
    }

    [Fact]
    public async Task UnknownAppointment_Returns404_AndWritesNoViewRow()
    {
        var s = Scenario();
        var (client, userId) = await ReceptionistAsync();
        var token = await TokenFromOtherAppointmentAsync(client, s);
        var before = WithDb(db => db.AuditEntries.Count(a => a.ActorUserId == userId && a.Action == AuditAction.RescheduleViewed));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Page(999999))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync(Page(999999), Form(s.PractitionerId, Slot(8, 0), token))).StatusCode);

        Assert.Equal(before,
            WithDb(db => db.AuditEntries.Count(a => a.ActorUserId == userId && a.Action == AuditAction.RescheduleViewed)));
        Assert.Empty(WithDb(db => db.AuditEntries.Where(a => a.Summary == ReschedulingService.ViewedSummary(999999)).ToList()));
    }

    [Fact]
    public async Task SuccessfulMove_Redirects_AndAddsNoViewRow()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();
        var token = await TokenFromOtherAppointmentAsync(client, s);

        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Cancelled, Appointment(id).Status);
        Assert.Empty(ViewRows(patient.UserId));
    }

    // ================= Moving =================

    [Fact]
    public async Task Reschedule_BooksTheNewTime_CancelsTheOriginal_FreesItsSlot_AndShowsTheMessage()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        var response = await PostAsync(client, originalId, s.PractitionerId, Slot(8, 20));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Reception/Schedule?date={Day:yyyy-MM-dd}", response.Headers.Location!.OriginalString);

        var original = Appointment(originalId);   // kept, not deleted
        Assert.Equal(AppointmentStatuses.Cancelled, original.Status);
        var moved = Assert.Single(Active(patient.Id));
        Assert.NotEqual(originalId, moved.Id);
        Assert.Equal(At(8, 20), moved.StartTime);
        Assert.Equal(At(8, 40), moved.EndTime);
        Assert.Equal(s.PractitionerId, moved.PractitionerId);
        Assert.Equal(AppointmentStatuses.Scheduled, moved.Status);

        // The schedule for the new day shows the message once, and the old slot is Free again.
        var schedule = await client.GetStringAsync(response.Headers.Location!.OriginalString);
        Assert.Contains("id=\"schedule-status\">Appointment moved to Mon 4 Mar 2030 at 08:20.<", schedule);
        Assert.DoesNotContain("id=\"schedule-status\"", await client.GetStringAsync(response.Headers.Location!.OriginalString));
        Assert.Equal(CellState.Free, await CellStateAsync(s.PractitionerId, At(9, 0)));
        Assert.Equal(CellState.Booked, await CellStateAsync(s.PractitionerId, At(8, 20)));

        // The patient sees the new time.
        var patientClient = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(patientClient, patient.Email, TestUsers.Password);
        var dashboard = await patientClient.GetStringAsync("/Patient");
        var upcoming = dashboard[dashboard.IndexOf("id=\"upcoming-heading\"", StringComparison.Ordinal)..];
        Assert.Contains("08:20 to 08:40", upcoming);
        Assert.DoesNotContain("09:00 to 09:20", upcoming);
    }

    [Fact]
    public async Task Reschedule_ToAnotherPractitionerAtTheSameFacility_Works()
    {
        var s = Scenario();
        var colleague = AddPractitioner(s.FacilityId);
        var patient = await AddPatientAsync();
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        await PostAsync(client, originalId, colleague.Id, Slot(9, 0));

        var moved = Assert.Single(Active(patient.Id));
        Assert.Equal(colleague.Id, moved.PractitionerId);
        Assert.Equal(At(9, 0), moved.StartTime);
        Assert.Equal(AppointmentStatuses.Cancelled, Appointment(originalId).Status);
    }

    [Fact]
    public async Task Reschedule_IsAudited_WithThePatientAsTarget_AndNoNamesOrReason()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        const string reason = "Synthetic reason that must stay private";
        var requestId = AddConfirmedRequest(patient.Id, s.FacilityId, reason);
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0), requestId: requestId);
        var (client, userId) = await ReceptionistAsync();

        await PostAsync(client, originalId, s.PractitionerId, Slot(9, 40));

        var moved = Assert.Single(Active(patient.Id));
        var audit = Assert.Single(Audits(userId));
        Assert.Equal(patient.UserId, audit.TargetUserId);
        Assert.Equal($"Appointment {originalId} on {Day:yyyy-MM-dd} 09:00 moved to appointment {moved.Id} on {Day:yyyy-MM-dd} 09:40",
            audit.Summary);
        Assert.DoesNotContain(patient.Name, audit.Summary);
        Assert.DoesNotContain(s.PractitionerName, audit.Summary);
        Assert.DoesNotContain(reason, audit.Summary);
        Assert.Equal("Appointment rescheduled", AuditService.Label(AuditAction.AppointmentRescheduled));
    }

    [Fact]
    public async Task Reschedule_MovesTheRequestLink_ToTheNewAppointment()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var requestId = AddConfirmedRequest(patient.Id, s.FacilityId, "Synthetic reason");
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0), requestId: requestId);
        var (client, _) = await ReceptionistAsync();

        await PostAsync(client, originalId, s.PractitionerId, Slot(8, 0));

        var moved = Assert.Single(Active(patient.Id));
        Assert.Equal(requestId, moved.AppointmentRequestId);
        Assert.Null(Appointment(originalId).AppointmentRequestId);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.AppointmentRequestId == requestId).ToList()));
    }

    [Fact]
    public async Task Reschedule_MovesTheFollowUpLink_ToTheNewAppointment()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var followUpId = AddBookedFollowUp(s, patient.Id, originalId);
        var (client, _) = await ReceptionistAsync();

        await PostAsync(client, originalId, s.PractitionerId, Slot(8, 40));

        var moved = Assert.Single(Active(patient.Id));
        var followUp = WithDb(db => db.FollowUps.AsNoTracking().Single(f => f.Id == followUpId));
        Assert.Equal(moved.Id, followUp.BookedAppointmentId);
        Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
        Assert.Null(moved.AppointmentRequestId);   // booked from a follow-up: no request link
    }

    [Fact]
    public async Task Reschedule_WorksForAnAppointmentWithNoRequest()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        var response = await PostAsync(client, originalId, s.PractitionerId, Slot(8, 0));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var moved = Assert.Single(Active(patient.Id));
        Assert.Null(moved.AppointmentRequestId);
        Assert.Null(Appointment(originalId).AppointmentRequestId);
    }

    [Fact]
    public async Task TakenSlot_IsRefused_TheOriginalStays_AndNothingIsBooked()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var someoneElse = await AddPatientAsync();
        var originalId = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        AddAppointment(someoneElse.Id, s.PractitionerId, At(8, 40));
        var (client, userId) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(originalId)));

        var response = await client.PostAsync(Page(originalId), Form(s.PractitionerId, Slot(8, 40), token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"reschedule-error\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(originalId).Status);
        Assert.Equal(originalId, Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList())).Id);
        Assert.Empty(Audits(userId));
    }

    [Theory]
    [InlineData(AppointmentStatuses.Cancelled, "Cancelled")]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    public async Task NonScheduledAppointment_IsRefused_WithAFriendlyPage(string status, string label)
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0), status);
        var (client, userId) = await ReceptionistAsync();

        var page = await client.GetAsync(Page(id));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("id=\"reschedule-refused\"", html);
        // Razor HTML-encodes the apostrophe, so compare with the encoded text.
        Assert.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(
            $"Only scheduled appointments can be moved. This appointment's status is {label}."), html);
        Assert.DoesNotContain("id=\"reschedule-form\"", html);

        var token = TestUsers.AntiforgeryToken(html);
        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"reschedule-error\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(status, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
        Assert.Empty(Audits(userId));
    }

    [Fact]
    public async Task PastAppointment_IsRefused()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, PastDay.ToDateTime(new TimeOnly(9, 0)));
        var (client, userId) = await ReceptionistAsync();

        var html = await client.GetStringAsync(Page(id));
        Assert.Contains("already started", html);
        Assert.DoesNotContain("id=\"reschedule-form\"", html);

        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), TestUsers.AntiforgeryToken(html)));
        Assert.Contains("already started", await response.Content.ReadAsStringAsync());
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
        Assert.Empty(Audits(userId));
    }

    [Fact]
    public async Task PastNewSlot_IsRefused_TheOriginalStays()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(id)));
        var pastSlot = PastDay.ToDateTime(new TimeOnly(8, 0)).ToString("yyyy-MM-ddTHH:mm");

        var response = await client.PostAsync(Page(id), Form(s.PractitionerId, pastSlot, token));

        Assert.Contains("id=\"reschedule-error\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
    }

    [Fact]
    public async Task PractitionerAtAnotherFacility_IsRefused()
    {
        var s = Scenario();
        var elsewhere = AddPractitioner(AddFacility());
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, userId) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(id)));

        var response = await client.PostAsync(Page(id), Form(elsewhere.Id, Slot(8, 0), token));

        Assert.Contains("same facility as the current appointment", await response.Content.ReadAsStringAsync());
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
        Assert.Empty(Audits(userId));
    }

    // ================= The schedule's Reschedule link =================

    [Fact]
    public async Task Schedule_ShowsRescheduleLink_ForScheduledFutureAppointmentsOnly()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var future = AddAppointment(patient.Id, s.PractitionerId, At(8, 0));
        var attended = AddAppointment(patient.Id, s.PractitionerId, At(8, 20), AppointmentStatuses.Completed);
        var missed = AddAppointment(patient.Id, s.PractitionerId, At(8, 40), AppointmentStatuses.Missed);
        var past = AddAppointment(patient.Id, s.PractitionerId, PastDay.ToDateTime(new TimeOnly(9, 0)));
        var (client, _) = await ReceptionistAsync();

        var futureDay = await client.GetStringAsync($"/Reception/Schedule/Data?date={Day:yyyy-MM-dd}");
        var pastDay = await client.GetStringAsync($"/Reception/Schedule/Data?date={PastDay:yyyy-MM-dd}");

        Assert.Contains($"href=\"{Page(future)}\"", futureDay);
        Assert.DoesNotContain($"href=\"{Page(attended)}\"", futureDay);
        Assert.DoesNotContain($"href=\"{Page(missed)}\"", futureDay);
        Assert.Contains(patient.Name, pastDay);
        Assert.DoesNotContain($"href=\"{Page(past)}\"", pastDay);
    }

    // ================= Who can see and use it =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (reception, _) = await ReceptionistAsync();
        // A real token from a receptionist's page, so only the role check can stop the POST.
        // It comes from ANOTHER patient's appointment, so any view row for this patient would
        // have been written by the refused requests.
        var token = await TokenFromOtherAppointmentAsync(reception, s);
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        foreach (var response in new[]
                 {
                     await client.GetAsync(Page(id)),
                     await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), token))
                 })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
        Assert.Empty(ViewRows(patient.UserId));
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        foreach (var response in new[]
                 {
                     await client.GetAsync(Page(id)),
                     await client.PostAsync(Page(id), Form(s.PractitionerId, Slot(8, 0), token))
                 })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Empty(ViewRows(patient.UserId));
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var s = Scenario();
        var patient = await AddPatientAsync();
        var id = AddAppointment(patient.Id, s.PractitionerId, At(9, 0));
        var (client, _) = await ReceptionistAsync();

        var response = await client.PostAsync(Page(id), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["practitionerId"] = s.PractitionerId.ToString(),
            ["startTime"] = Slot(8, 0)
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AppointmentStatuses.Scheduled, Appointment(id).Status);
        Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == patient.Id).ToList()));
    }

    // ================= Race: someone else moves it meanwhile (service level) =================

    // The other receptionist moves the same appointment (to 09:20) while BookingService is saving
    // ours (09:00). Our re-check sees the original is no longer Scheduled: our new appointment is
    // cancelled (kept, not deleted), and the original was moved exactly once.
    [Fact]
    public async Task Race_MovedElsewhereDuringBooking_CancelsOurNewAppointment()
    {
        var race = RaceSetup.Create();
        RescheduleOutcome? other = null;
        race.Interceptor.Arm<Appointment>(async () =>
        {
            await using var otherDb = new ApplicationDbContext(race.Options);
            other = await RaceSetup.NewService(otherDb)
                .RescheduleAsync(RaceSetup.OriginalId, RaceSetup.PractitionerId, Slot(9, 20), "race-actor-b");
        });

        var ours = await race.Service.RescheduleAsync(RaceSetup.OriginalId, RaceSetup.PractitionerId, Slot(9, 0), "race-actor-a");

        Assert.Equal(RescheduleOutcomeKind.Rescheduled, other!.Kind);
        Assert.Equal(RescheduleOutcomeKind.ChangedByOther, ours.Kind);
        Assert.Equal(ReschedulingService.ChangedByOtherMessage, ours.Message);

        using var check = new ApplicationDbContext(race.Options);
        var all = check.Appointments.AsNoTracking().OrderBy(a => a.Id).ToList();
        Assert.Equal(4, all.Count);   // original + attended + theirs + ours: nothing deleted
        Assert.Equal(AppointmentStatuses.Cancelled, all.Single(a => a.Id == RaceSetup.OriginalId).Status);
        var winner = Assert.Single(all, a => a.Status == AppointmentStatuses.Scheduled);   // moved exactly once
        Assert.Equal(At(9, 20), winner.StartTime);
        Assert.Equal(other.NewAppointmentId, winner.Id);
        var loser = all.Single(a => a.StartTime == At(9, 0) && a.Id != RaceSetup.OriginalId);
        Assert.Equal(AppointmentStatuses.Cancelled, loser.Status);
        Assert.Null(loser.AppointmentRequestId);
        Assert.Equal(winner.Id, check.FollowUps.AsNoTracking().Single().BookedAppointmentId);
        var audit = Assert.Single(check.AuditEntries.ToList());
        Assert.Equal("race-actor-b", audit.ActorUserId);
    }

    // ================= Start-time boundary inside the move (review fix) =================

    // The clock says exactly the original's start time: "has started" (start <= now), so it is
    // refused. Nothing is booked and the original, its follow-up link and the audit log are unchanged.
    [Fact]
    public async Task StartEqualsNow_IsRefused_NothingIsBooked_OriginalUnchanged()
    {
        var clock = new MovableTime(ClinicUtc(At(8, 0)));   // the original starts at 08:00
        var race = RaceSetup.Create(clock);

        var outcome = await race.Service.RescheduleAsync(RaceSetup.OriginalId, RaceSetup.PractitionerId, Slot(9, 0), "race-actor-a");

        Assert.Equal(RescheduleOutcomeKind.Refused, outcome.Kind);
        Assert.Contains("already started", outcome.Message);
        AssertOriginalUntouched(race, expectedAppointments: 2);
    }

    // The checks pass at 07:59; the clock reaches 08:00 (the original's start) while our new
    // appointment is being saved. The re-check sees it has started: our new appointment is
    // cancelled (kept, not deleted) and the original stays as it was.
    [Fact]
    public async Task ClockPassesStartDuringBooking_IsRefused_OurNewAppointmentIsCancelled()
    {
        var clock = new MovableTime(ClinicUtc(At(7, 59)));
        var race = RaceSetup.Create(clock);
        race.Interceptor.Arm<Appointment>(() =>
        {
            clock.UtcNow = ClinicUtc(At(8, 0));
            return Task.CompletedTask;
        });

        var outcome = await race.Service.RescheduleAsync(RaceSetup.OriginalId, RaceSetup.PractitionerId, Slot(9, 0), "race-actor-a");

        Assert.Equal(RescheduleOutcomeKind.Refused, outcome.Kind);
        Assert.Contains("already started", outcome.Message);
        AssertOriginalUntouched(race, expectedAppointments: 3);
        using var check = new ApplicationDbContext(race.Options);
        var ours = check.Appointments.AsNoTracking().Single(a => a.StartTime == At(9, 0));
        Assert.Equal(AppointmentStatuses.Cancelled, ours.Status);
    }

    // Original still Scheduled with its follow-up link, nothing else Scheduled, no audit row.
    private static void AssertOriginalUntouched(RaceSetup race, int expectedAppointments)
    {
        using var check = new ApplicationDbContext(race.Options);
        var all = check.Appointments.AsNoTracking().ToList();
        Assert.Equal(expectedAppointments, all.Count);
        var original = all.Single(a => a.Id == RaceSetup.OriginalId);
        Assert.Equal(AppointmentStatuses.Scheduled, original.Status);
        Assert.Equal(At(8, 0), original.StartTime);
        Assert.Equal(RaceSetup.OriginalId, Assert.Single(all, a => a.Status == AppointmentStatuses.Scheduled).Id);
        Assert.Equal(RaceSetup.OriginalId, check.FollowUps.AsNoTracking().Single().BookedAppointmentId);
        Assert.Empty(check.AuditEntries.ToList());
    }

    // Clinic time is UTC+2, so clinic 08:00 is 06:00 UTC.
    private static DateTimeOffset ClinicUtc(DateTime clinicLocal) =>
        new(DateTime.SpecifyKind(clinicLocal.AddHours(-2), DateTimeKind.Unspecified), TimeSpan.Zero);

    // A clock a test can move forward.
    private sealed class MovableTime(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    // Runs an action once, just before the first save that adds or changes an entity of the armed type.
    private sealed class OneShotInterceptor : SaveChangesInterceptor
    {
        private Type? _trigger;
        private Func<Task>? _action;

        public void Arm<T>(Func<Task> action)
        {
            _trigger = typeof(T);
            _action = action;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_action is not null && eventData.Context!.ChangeTracker.Entries()
                    .Any(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.GetType() == _trigger))
            {
                var action = _action;
                _action = null;   // disarm first: the action saves too
                await action();
            }
            return result;
        }
    }

    private sealed class RaceSetup
    {
        public const int OriginalId = 1;
        public const int PractitionerId = 1;

        public required DbContextOptions<ApplicationDbContext> Options { get; init; }
        public required OneShotInterceptor Interceptor { get; init; }
        public required ReschedulingService Service { get; init; }

        public static RaceSetup Create(TimeProvider? time = null)
        {
            var interceptor = new OneShotInterceptor();
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase("RescheduleRace-" + Guid.NewGuid())
                .AddInterceptors(interceptor)
                .Options;

            using (var seed = new ApplicationDbContext(options))
            {
                seed.Facilities.Add(new Facility { Id = 1, Name = "Race Test Clinic", Location = "Test Town", IsActive = true });
                seed.Practitioners.Add(new Practitioner { Id = PractitionerId, FullName = "Race Practitioner", FacilityId = 1, IsActive = true });
                seed.WorkingHours.Add(new WorkingHours
                {
                    PractitionerId = PractitionerId,
                    DayOfWeek = Day.DayOfWeek,
                    StartTime = TimeSpan.FromHours(8),
                    EndTime = TimeSpan.FromHours(10),
                    SlotLengthMinutes = 20
                });
                seed.Patients.Add(new Patient
                {
                    Id = 1, FullName = "Race Patient", IdType = "Passport", IdNumber = "RACE0001",
                    DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "race-user"
                });
                seed.Appointments.AddRange(
                    new Appointment
                    {
                        Id = OriginalId, PatientId = 1, PractitionerId = PractitionerId,
                        StartTime = At(8, 0), EndTime = At(8, 20), Status = AppointmentStatuses.Scheduled
                    },
                    new Appointment
                    {
                        Id = 2, PatientId = 1, PractitionerId = PractitionerId,
                        StartTime = new DateTime(2026, 1, 5, 9, 0, 0), EndTime = new DateTime(2026, 1, 5, 9, 20, 0),
                        Status = AppointmentStatuses.Completed
                    });
                seed.FollowUps.Add(new FollowUp
                {
                    Id = 1, AppointmentId = 2, DueBy = Day, Status = FollowUpStatuses.Booked,
                    BookedAppointmentId = OriginalId, CreatedByUserId = "race-clinician"
                });
                seed.SaveChanges();
            }

            return new RaceSetup
            {
                Options = options,
                Interceptor = interceptor,
                Service = NewService(new ApplicationDbContext(options), time)
            };
        }

        public static ReschedulingService NewService(ApplicationDbContext db, TimeProvider? time = null)
        {
            var clock = new ClinicTime(time ?? TimeProvider.System);
            var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
            var booking = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
            return new ReschedulingService(db, slots, booking, new AuditService(db), clock);
        }
    }

    // ================= Helpers =================

    private sealed record Setup(int FacilityId, int PractitionerId, string PractitionerName, string ClinicianUserId);
    private sealed record PatientInfo(int Id, string Name, string UserId, string Email);
    private sealed record PractitionerInfo(int Id, string Name);

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private Appointment Appointment(int id) => WithDb(db => db.Appointments.AsNoTracking().Single(a => a.Id == id));

    // The patient's Scheduled appointments (attended ones from setup are not counted).
    private List<Appointment> Active(int patientId) =>
        WithDb(db => db.Appointments.AsNoTracking()
            .Where(a => a.PatientId == patientId && a.Status == AppointmentStatuses.Scheduled).ToList());

    private List<AuditEntry> Audits(string actorUserId) =>
        WithDb(db => db.AuditEntries
            .Where(a => a.ActorUserId == actorUserId && a.Action == AuditAction.AppointmentRescheduled)
            .OrderBy(a => a.Id).ToList());

    // RescheduleViewed rows whose target is this patient's account.
    private List<AuditEntry> ViewRows(string patientUserId) =>
        WithDb(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditAction.RescheduleViewed && a.TargetUserId == patientUserId)
            .OrderBy(a => a.Id).ToList());

    // An antiforgery token from the Reschedule page of ANOTHER patient's appointment, so the
    // view row that GET writes never targets the patient a test is checking.
    private async Task<string> TokenFromOtherAppointmentAsync(HttpClient client, Setup s)
    {
        var other = await AddPatientAsync();
        var otherId = AddAppointment(other.Id, s.PractitionerId, At(9, 40));
        return TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(otherId)));
    }

    private async Task<CellState> CellStateAsync(int practitionerId, DateTime time)
    {
        using var scope = _factory.Services.CreateScope();
        var board = await scope.ServiceProvider.GetRequiredService<ScheduleService>().GetBoardAsync(DateOnly.FromDateTime(time));
        return board.Facilities.SelectMany(f => f.Columns).Single(c => c.PractitionerId == practitionerId).Cells[time].State;
    }

    private async Task<(HttpClient Client, string UserId)> ReceptionistAsync()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var client = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(client, email, TestUsers.Password)).StatusCode);
        return (client, WithDb(db => db.Users.Single(u => u.Email == email).Id));
    }

    // A facility with one practitioner (Mondays 08:00-10:00, 20-minute slots) and a clinician account.
    private Setup Scenario()
    {
        var clinicianId = WithDb(db =>
        {
            var user = new ApplicationUser { UserName = "synthetic.clinician." + Suffix(), IsActive = true };
            db.Users.Add(user);
            db.SaveChanges();
            return user.Id;
        });
        var facilityId = AddFacility();
        var practitioner = AddPractitioner(facilityId);
        return new Setup(facilityId, practitioner.Id, practitioner.Name, clinicianId);
    }

    private int AddFacility() => WithDb(db =>
    {
        var facility = new Facility { Name = "Synthetic Clinic " + Suffix(), Location = "Test Location", IsActive = true };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    });

    private PractitionerInfo AddPractitioner(int facilityId, bool isActive = true) => WithDb(db =>
    {
        var practitioner = new Practitioner
        {
            FullName = "Synthetic Practitioner " + Suffix(),
            Specialty = "General practice",
            FacilityId = facilityId,
            IsActive = isActive
        };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitioner.Id,
            DayOfWeek = Day.DayOfWeek,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(10),
            SlotLengthMinutes = 20
        });
        db.SaveChanges();
        return new PractitionerInfo(practitioner.Id, practitioner.FullName);
    });

    private async Task<PatientInfo> AddPatientAsync()
    {
        var name = "Synthetic Patient " + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, name, "TEST" + Suffix());
        return WithDb(db =>
        {
            var p = db.Patients.Single(x => x.ApplicationUser.Email == email);
            return new PatientInfo(p.Id, name, p.ApplicationUserId, email);
        });
    }

    private int AddAppointment(int patientId, int practitionerId, DateTime start,
        string status = AppointmentStatuses.Scheduled, int? requestId = null) => WithDb(db =>
    {
        var appointment = new Appointment
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status,
            AppointmentRequestId = requestId
        };
        db.Appointments.Add(appointment);
        db.SaveChanges();
        return appointment.Id;
    });

    private int AddConfirmedRequest(int patientId, int facilityId, string reason) => WithDb(db =>
    {
        var request = new AppointmentRequest
        {
            TrackingReference = "MCT-TEST-" + Suffix(),
            Status = AppointmentRequestStatuses.Confirmed,
            FacilityId = facilityId,
            TargetDate = Day,
            Reason = reason,
            PatientId = patientId
        };
        db.AppointmentRequests.Add(request);
        db.SaveChanges();
        return request.Id;
    });

    // An attended appointment last month with a follow-up that was booked as bookedAppointmentId.
    private int AddBookedFollowUp(Setup s, int patientId, int bookedAppointmentId)
    {
        var attendedId = AddAppointment(patientId, s.PractitionerId, PastDay.ToDateTime(new TimeOnly(8, 0)), AppointmentStatuses.Completed);
        return WithDb(db =>
        {
            var f = new FollowUp
            {
                AppointmentId = attendedId,
                DueBy = Day,
                Status = FollowUpStatuses.Booked,
                BookedAppointmentId = bookedAppointmentId,
                CreatedByUserId = s.ClinicianUserId
            };
            db.FollowUps.Add(f);
            db.SaveChanges();
            return f.Id;
        });
    }

    private static FormUrlEncodedContent Form(int practitionerId, string startTime, string token) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["practitionerId"] = practitionerId.ToString(),
            ["startTime"] = startTime
        });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, int appointmentId, int practitionerId, string startTime)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(appointmentId)));
        return await client.PostAsync(Page(appointmentId), Form(practitionerId, startTime, token));
    }
}
