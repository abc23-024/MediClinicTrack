using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// US05 tasks 5.2/5.3 (tests = 5.5): a receptionist confirms a pending request into an
// appointment at /Reception/Triage/Confirm/{id}. All names, references and reasons are synthetic.
public class ConfirmTests : IClassFixture<TestAppFactory>
{
    private const string Reason = "Synthetic reason for visit: sore knee after a fall, needs a check";
    private readonly TestAppFactory _factory;

    public ConfirmTests(TestAppFactory factory) => _factory = factory;

    // Two weeks from today (clinic time), so every slot is in the future whenever the tests run.
    private static DateOnly Day =>
        DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime).AddDays(14);

    private static DateTime At(int hour, int minute) => Day.ToDateTime(new TimeOnly(hour, minute));
    private static string Slot(int hour, int minute) => At(hour, minute).ToString("yyyy-MM-ddTHH:mm");
    private static string PageFor(int requestId) => $"/Reception/Triage/Confirm/{requestId}";
    private static string PageWithSlots(Scenario s) =>
        $"{PageFor(s.RequestId)}?practitionerId={s.PractitionerId}&date={Day:yyyy-MM-dd}";

    // ---- Who can get in ----

    [Fact]
    public async Task Receptionist_CanOpenConfirmPage_AndSeesTheFullRequest()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync(PageFor(s.RequestId));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(s.Reference, html);
        Assert.Contains(s.PatientName, html);
        Assert.Contains(s.FacilityName, html);
        Assert.Contains(Reason, html);                               // full reason, not the preview
        Assert.Contains("id=\"app-sidebar\"", html);                 // staff layout
        Assert.Contains("<label for=\"confirm-practitioner\"", html);
        Assert.Contains($"value=\"{Day:yyyy-MM-dd}\"", html);        // date defaults to the date wanted
        Assert.DoesNotContain("style=\"", BodyOf(html));
    }

    [Fact]
    public async Task OpeningConfirmPage_RecordsOneConfirmViewedAudit_WithPatientTarget_AndNoReason()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync(PageFor(s.RequestId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var audits = WithDb(db => db.AuditEntries
            .Where(a => a.Action == AuditAction.ConfirmViewed && a.Summary.Contains($"#{s.RequestId}"))
            .ToList());

        var audit = Assert.Single(audits);
        Assert.Contains($"#{s.RequestId}", audit.Summary);
        Assert.DoesNotContain(Reason, audit.Summary);
        Assert.DoesNotContain(s.PatientName, audit.Summary);

        var patientUserId = WithDb(db => db.Patients
            .Where(p => p.Id == s.PatientId)
            .Select(p => p.ApplicationUserId)
            .Single());
        Assert.Equal(patientUserId, audit.TargetUserId);
    }

    [Fact]
    public async Task OpeningConfirmPage_ForMissingRequest_RecordsNoConfirmViewedAudit()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        const int missingId = 999_999;

        var before = WithDb(db => db.AuditEntries.Count(a =>
            a.Action == AuditAction.ConfirmViewed && a.Summary.Contains($"#{missingId}")));

        var response = await client.GetAsync(PageFor(missingId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var after = WithDb(db => db.AuditEntries.Count(a =>
            a.Action == AuditAction.ConfirmViewed && a.Summary.Contains($"#{missingId}")));
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OpeningConfirmPage_DeniedRole_RecordsNoConfirmViewedAudit(string role)
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(PageFor(s.RequestId));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);

        var count = WithDb(db => db.AuditEntries.Count(a =>
            a.Action == AuditAction.ConfirmViewed && a.Summary.Contains($"#{s.RequestId}")));
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused_OnGetAndPost(string role)
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var get = await client.GetAsync(PageFor(s.RequestId));
        var post = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(8, 0)));

        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", get.Headers.Location!.PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", post.Headers.Location!.PathAndQuery);
        Assert.Equal(0, AppointmentCount(s.PatientId));
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(s.RequestId));
    }



    [Fact]
    public async Task SignedOutUser_IsSentToLogin_OnGetAndPost()
    {
        var s = await CreateScenarioAsync();
        var client = TestUsers.CreateClient(_factory);
        var get = await client.GetAsync(PageFor(s.RequestId));
        var post = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(8, 0)));

        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", get.Headers.Location!.PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", post.Headers.Location!.PathAndQuery);
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    // ---- What the page offers ----

    [Fact]
    public async Task OnlyActivePractitionersAtTheRequestsFacility_AreListed()
    {
        var s = await CreateScenarioAsync();
        var inactive = AddPractitioner(s.FacilityId, isActive: false);
        var otherFacility = AddPractitioner(AddFacility(), isActive: true);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(PageFor(s.RequestId));

        Assert.Contains(s.PractitionerName, html);
        Assert.DoesNotContain(inactive.Name, html);
        Assert.DoesNotContain(otherFacility.Name, html);
    }

    [Fact]
    public async Task OnlyFreeSlots_AreShown()
    {
        var s = await CreateScenarioAsync();
        AddAppointment(s.PatientId, s.PractitionerId, At(8, 20));                               // taken
        AddAppointment(s.PatientId, s.PractitionerId, At(8, 40), AppointmentStatuses.Cancelled); // freed
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync(PageWithSlots(s));

        Assert.Contains($"value=\"{Slot(8, 0)}\"", html);
        Assert.DoesNotContain($"value=\"{Slot(8, 20)}\"", html);
        Assert.Contains($"value=\"{Slot(8, 40)}\"", html);
        Assert.Contains($"value=\"{Slot(9, 40)}\"", html);
        Assert.DoesNotContain($"value=\"{Slot(10, 0)}\"", html);   // shift ends at 10:00
    }

    // ---- Confirming ----

    [Fact]
    public async Task ValidConfirm_BooksOneAppointment_ConfirmsRequest_AndAuditsOnce()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 0), token));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Reception/Triage", response.Headers.Location!.OriginalString);

        var appointment = Assert.Single(WithDb(db => db.Appointments.Where(a => a.PatientId == s.PatientId).ToList()));
        Assert.Equal(AppointmentStatuses.Scheduled, appointment.Status);
        Assert.Equal(s.PractitionerId, appointment.PractitionerId);
        Assert.Equal(At(9, 0), appointment.StartTime);
        Assert.Equal(At(9, 20), appointment.EndTime);
        Assert.Equal(AppointmentRequestStatuses.Confirmed, StatusOf(s.RequestId));
        // Task B2: the appointment links back to the request it was confirmed from.
        Assert.Equal(s.RequestId, appointment.AppointmentRequestId);

        var audit = Assert.Single(WithDb(db => db.AuditEntries
            .Where(a => a.Action == AuditAction.AppointmentConfirmed && a.Summary.Contains(s.Reference)).ToList()));
        Assert.Contains($"appointment {appointment.Id}", audit.Summary);
        Assert.Contains(At(9, 0).ToString("yyyy-MM-dd HH:mm"), audit.Summary);
        Assert.DoesNotContain(s.PatientName, audit.Summary);
        Assert.DoesNotContain("sore knee", audit.Summary);
        var applicationUserId = WithDb(db => db.Patients
            .Where(p => p.Id == s.PatientId)
            .Select(p => p.ApplicationUserId)
            .Single());
        Assert.Equal(applicationUserId, audit.TargetUserId);

        // The list shows the success message once, and the request has left the list.
        var list = await client.GetStringAsync("/Reception/Triage");
        Assert.Contains($"Request {s.Reference} is confirmed", list);
        Assert.DoesNotContain($"Confirm/{s.RequestId}\"", list);
    }

    [Fact]
    public async Task AfterConfirm_TriageList_ShowsStatusMessage_InsideTheSuccessAlert_Once()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);
        await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 20), token));

        var list = await client.GetStringAsync("/Reception/Triage");

        var alert = System.Text.RegularExpressions.Regex.Match(list,
            "<div class=\"alert alert-success\" role=\"status\">([^<]*)</div>");
        Assert.True(alert.Success, "The success alert was not found on the triage list.");
        Assert.Contains($"Request {s.Reference} is confirmed", WebUtility.HtmlDecode(alert.Groups[1].Value));
        // Shown once: not repeated as plain text in the filter panel.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(list, $"Request {s.Reference} is confirmed"));

        // The message is TempData, so it is gone on the next visit.
        var again = await client.GetStringAsync("/Reception/Triage");
        Assert.DoesNotContain("alert alert-success", again);
    }

    [Fact]
    public async Task TakenSlot_ShowsMessage_KeepsRequestPending_AndBooksNothing()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);
        var other = await CreateScenarioAsync();
        AddAppointment(other.PatientId, s.PractitionerId, At(9, 0));   // someone else got 09:00 first

        var response = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 0), token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Slot already taken", html);
        Assert.DoesNotContain($"value=\"{Slot(9, 0)}\"", html);         // refreshed slots
        Assert.Contains($"value=\"{Slot(9, 20)}\"", html);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(s.RequestId));
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    [Fact]
    public async Task OffGridTime_IsRefused()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 7), token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("not a valid slot", html);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(s.RequestId));
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    [Fact]
    public async Task PractitionerAtAnotherFacility_IsRefused()
    {
        var s = await CreateScenarioAsync();
        var elsewhere = AddPractitioner(AddFacility(), isActive: true);
        AddWorkingHours(elsewhere.Id);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var response = await client.PostAsync(PageFor(s.RequestId), Form(elsewhere.Id, Slot(9, 0), token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("works at the facility the patient asked for", html);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(s.RequestId));
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    [Fact]
    public async Task AlreadyConfirmedRequest_CannotBeConfirmedAgain()
    {
        var s = await CreateScenarioAsync(AppointmentRequestStatuses.Confirmed);
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, await CreateScenarioAsync());

        var page = await client.GetStringAsync(PageWithSlots(s));
        var response = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 0), token));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("already been handled", page);
        Assert.Contains("<strong>Confirmed</strong>", page);
        Assert.DoesNotContain("name=\"startTime\"", page);   // no slot buttons
        Assert.DoesNotContain("name=\"practitionerId\"", page);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("already been handled", html);
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    [Fact]
    public async Task UnknownRequest_Gives404_OnGetAndPost()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(client, s);

        var get = await client.GetAsync(PageFor(999_999));
        var post = await client.PostAsync(PageFor(999_999), Form(s.PractitionerId, Slot(9, 0), token));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var s = await CreateScenarioAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 0)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(s.RequestId));
        Assert.Equal(0, AppointmentCount(s.PatientId));
    }

    [Fact]
    public async Task AfterConfirm_PatientDashboard_ShowsTheAppointment_AndConfirmed()
    {
        var s = await CreateScenarioAsync();
        var staff = await TestUsers.SignedInClientAsync(_factory, "Receptionist");
        var token = await TokenAsync(staff, s);
        var confirm = await staff.PostAsync(PageFor(s.RequestId), Form(s.PractitionerId, Slot(9, 40), token));
        Assert.Equal(HttpStatusCode.Redirect, confirm.StatusCode);

        var patient = TestUsers.CreateClient(_factory);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(patient, s.PatientEmail, TestUsers.Password)).StatusCode);
        var html = await patient.GetStringAsync("/Patient");

        Assert.Contains(s.PractitionerName, html);
        Assert.Contains("09:40", html);
        Assert.Contains(s.Reference, html);
        Assert.Contains(">Confirmed<", html);
    }

    // ---- Same-request race (service level, so the timing can be forced) ----

    // Another receptionist confirms the request while BookingService is saving our appointment.
    // The re-check before saving spots it: our appointment is cancelled, not deleted.
    [Fact]
    public async Task Race_RequestConfirmedDuringBooking_CancelsOurAppointment()
    {
        var race = RaceSetup.Create();
        race.Interceptor.Arm<Appointment>(race.ConfirmRequestElsewhere);

        var outcome = await race.Service.ConfirmAsync(RaceSetup.RequestId, RaceSetup.PractitionerId,
            race.Slot, "race-actor");

        Assert.Equal(ConfirmOutcomeKind.ConfirmedByOther, outcome.Kind);
        Assert.Equal(ConfirmationService.ConfirmedByOtherMessage, outcome.Message);
        race.AssertOurAppointmentCancelledAndNoAudit();
    }

    // The other confirmation lands in the tiny gap after the re-check. The Status concurrency
    // token makes our save fail instead of overwriting; again our appointment is cancelled.
    [Fact]
    public async Task Race_RequestConfirmedAfterRecheck_IsCaughtByConcurrencyToken()
    {
        var race = RaceSetup.Create();
        race.Interceptor.Arm<AppointmentRequest>(race.ConfirmRequestElsewhere);

        var outcome = await race.Service.ConfirmAsync(RaceSetup.RequestId, RaceSetup.PractitionerId,
            race.Slot, "race-actor");

        Assert.Equal(ConfirmOutcomeKind.ConfirmedByOther, outcome.Kind);
        race.AssertOurAppointmentCancelledAndNoAudit();
    }

    // Runs an action once, just before the first save that adds or changes an entity of the armed type.
    private sealed class OneShotInterceptor : SaveChangesInterceptor
    {
        private Type? _trigger;
        private Action? _action;

        public void Arm<T>(Action action)
        {
            _trigger = typeof(T);
            _action = action;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_action is not null && eventData.Context!.ChangeTracker.Entries()
                    .Any(e => e.State is EntityState.Added or EntityState.Modified && e.Entity.GetType() == _trigger))
            {
                var action = _action;
                _action = null;   // disarm first: the action saves too
                action();
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class RaceSetup
    {
        public const int RequestId = 1;
        public const int PractitionerId = 1;
        private const int PatientId = 1;

        public required DbContextOptions<ApplicationDbContext> Options { get; init; }
        public required OneShotInterceptor Interceptor { get; init; }
        public required ConfirmationService Service { get; init; }
        public string Slot => ConfirmTests.Slot(9, 0);

        public static RaceSetup Create()
        {
            var interceptor = new OneShotInterceptor();
            // One options object for every context here, so they all share one model.
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase("ConfirmRace-" + Guid.NewGuid())
                .AddInterceptors(interceptor)
                .Options;

            using (var seed = new ApplicationDbContext(options))
            {
                seed.Facilities.Add(new Facility { Id = 1, Name = "Race Test Clinic", Location = "Test Town" });
                seed.Practitioners.Add(new Practitioner { Id = PractitionerId, FullName = "Race Practitioner", FacilityId = 1 });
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
                    Id = PatientId,
                    FullName = "Race Patient",
                    IdType = "Passport",
                    IdNumber = "RACE0001",
                    DateOfBirth = new DateOnly(1990, 1, 15),
                    ApplicationUserId = "race-user"
                });
                seed.AppointmentRequests.Add(new AppointmentRequest
                {
                    Id = RequestId,
                    TrackingReference = "MCT-RACE-000001",
                    FacilityId = 1,
                    TargetDate = Day,
                    Reason = "Synthetic race reason",
                    PatientId = PatientId
                });
                seed.SaveChanges();
            }

            var db = new ApplicationDbContext(options);
            var clock = new ClinicTime(TimeProvider.System);
            var slots = new SlotService(db, NullLogger<SlotService>.Instance, clock);
            var booking = new BookingService(db, slots, clock, NullLogger<BookingService>.Instance);
            return new RaceSetup
            {
                Options = options,
                Interceptor = interceptor,
                Service = new ConfirmationService(db, slots, booking, new AuditService(db))
            };
        }

        // "The other receptionist": a separate context saves the request as Confirmed.
        public void ConfirmRequestElsewhere()
        {
            using var other = new ApplicationDbContext(Options);
            other.AppointmentRequests.Single(r => r.Id == RequestId).Status = AppointmentRequestStatuses.Confirmed;
            other.SaveChanges();
        }

        public void AssertOurAppointmentCancelledAndNoAudit()
        {
            using var check = new ApplicationDbContext(Options);
            var appointment = Assert.Single(check.Appointments.ToList());   // kept, not deleted
            Assert.Equal(AppointmentStatuses.Cancelled, appointment.Status);
            Assert.Null(appointment.AppointmentRequestId);   // task B2: no link on a cancelled race loser
            Assert.Equal(AppointmentRequestStatuses.Confirmed, check.AppointmentRequests.Single().Status);
            Assert.Empty(check.AuditEntries.ToList());
        }
    }

    // ---- Helpers ----

    private sealed record Scenario(
        int RequestId, string Reference, int PatientId, string PatientName, string PatientEmail,
        int FacilityId, string FacilityName, int PractitionerId, string PractitionerName);

    // A facility, an active practitioner working 08:00-10:00 on Day (20-minute slots),
    // a patient, and one request for Day.
    private async Task<Scenario> CreateScenarioAsync(string status = AppointmentRequestStatuses.Pending)
    {
        var facilityName = "Synthetic Clinic " + Suffix();
        var facilityId = AddFacility(facilityName);
        var practitioner = AddPractitioner(facilityId, isActive: true);
        AddWorkingHours(practitioner.Id);

        var patientName = "Synthetic Patient " + Suffix();
        var email = await TestUsers.CreatePatientAsync(_factory, patientName, "TEST" + Suffix());
        var patientId = WithDb(db => db.Patients.Single(p => p.ApplicationUser.Email == email).Id);

        var reference = "MCT-TEST-" + Suffix();
        var requestId = WithDb(db =>
        {
            var request = new AppointmentRequest
            {
                TrackingReference = reference,
                Status = status,
                FacilityId = facilityId,
                TargetDate = Day,
                Reason = Reason,
                PatientId = patientId
            };
            db.AppointmentRequests.Add(request);
            db.SaveChanges();
            return request.Id;
        });

        return new Scenario(requestId, reference, patientId, patientName, email,
            facilityId, facilityName, practitioner.Id, practitioner.Name);
    }

    // The anti-forgery token from the confirm page's slot form (same token works for any form).
    private static async Task<string> TokenAsync(HttpClient client, Scenario s) =>
        TestUsers.AntiforgeryToken(await client.GetStringAsync(PageWithSlots(s)));

    private static FormUrlEncodedContent Form(int practitionerId, string startTime, string? token = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["practitionerId"] = practitionerId.ToString(),
            ["startTime"] = startTime
        };
        if (token is not null) fields["__RequestVerificationToken"] = token;
        return new FormUrlEncodedContent(fields);
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string BodyOf(string html)
    {
        var start = html.IndexOf("<main", StringComparison.Ordinal);
        var end = html.IndexOf("</main>", StringComparison.Ordinal);
        return start >= 0 && end > start ? html[start..end] : html;
    }

    private T WithDb<T>(Func<ApplicationDbContext, T> work)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = work(db);
        db.SaveChanges();
        return result;
    }

    private int AppointmentCount(int patientId) => WithDb(db => db.Appointments.Count(a => a.PatientId == patientId));

    private string StatusOf(int requestId) =>
        WithDb(db => db.AppointmentRequests.AsNoTracking().Single(r => r.Id == requestId).Status);

    private int AddFacility(string? name = null) => WithDb(db =>
    {
        var facility = new Facility { Name = name ?? "Synthetic Clinic " + Suffix(), Location = "Test Location" };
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

    private void AddWorkingHours(int practitionerId) => WithDb(db =>
    {
        db.WorkingHours.Add(new WorkingHours
        {
            PractitionerId = practitionerId,
            DayOfWeek = Day.DayOfWeek,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(10),
            SlotLengthMinutes = 20
        });
        return 0;
    });

    private void AddAppointment(int patientId, int practitionerId, DateTime start,
        string status = AppointmentStatuses.Scheduled) => WithDb(db =>
    {
        db.Appointments.Add(new Appointment
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status
        });
        return 0;
    });
}
