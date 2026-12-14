using System.Net;
using System.Text.RegularExpressions;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediClinicTrack.Tests;

// Task C3: reception lists open follow-ups and books them. All data is synthetic.
public class FollowUpBookingTests : IClassFixture<TestAppFactory>
{
    private const string ListPage = "/Reception/FollowUps";
    private readonly TestAppFactory _factory;

    // A Monday far in the future, so every slot on it is bookable.
    private static readonly DateOnly Day = new(2030, 3, 4);

    public FollowUpBookingTests(TestAppFactory factory) => _factory = factory;

    private static DateOnly ClinicToday => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime);
    private static string BookPage(int id) => $"{ListPage}/Book/{id}";
    private static string Slot(int hour, int minute) => Day.ToDateTime(new TimeOnly(hour, minute)).ToString("yyyy-MM-ddTHH:mm");

    // ================= The list =================

    [Fact]
    public async Task List_ShowsOpenFollowUps_OverdueFirst_ThenByDueBy_WithOverdueInWords()
    {
        var s = Scenario();
        var later = await AddFollowUpAsync(s, ClinicToday.AddDays(20), note: "Synthetic later note " + Suffix());
        var soon = await AddFollowUpAsync(s, ClinicToday.AddDays(2));
        var overdue = await AddFollowUpAsync(s, ClinicToday.AddDays(-4));
        var booked = await AddFollowUpAsync(s, ClinicToday.AddDays(1), FollowUpStatuses.Booked);
        var closed = await AddFollowUpAsync(s, ClinicToday.AddDays(1), FollowUpStatuses.Closed);
        var (client, _) = await ReceptionistAsync();

        var html = await client.GetStringAsync(ListPage);
        var table = Regex.Match(html, "<table[^>]*id=\"followups-table\"[\\s\\S]*?</table>").Value;

        Assert.DoesNotContain(booked.PatientName, table);
        Assert.DoesNotContain(closed.PatientName, table);
        Assert.True(table.IndexOf(overdue.PatientName) >= 0);
        Assert.True(table.IndexOf(overdue.PatientName) < table.IndexOf(soon.PatientName));
        Assert.True(table.IndexOf(soon.PatientName) < table.IndexOf(later.PatientName));

        var overdueRow = Row(table, overdue.Id);
        Assert.Contains(">Overdue<", overdueRow);
        Assert.Contains(s.PractitionerName, overdueRow);
        Assert.Contains($"datetime=\"{overdue.DueBy:yyyy-MM-dd}\"", overdueRow);
        Assert.Contains("No note", overdueRow);
        Assert.Contains($"href=\"{BookPage(overdue.Id)}\"", overdueRow);

        var laterRow = Row(table, later.Id);
        Assert.DoesNotContain(">Overdue<", laterRow);
        Assert.Contains(later.Note!, laterRow);
    }

    [Fact]
    public async Task List_IsAuditedOncePerLoad_WithoutNames_AndIsNotCached()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, ClinicToday.AddDays(3), note: "Synthetic audit note " + Suffix());
        var (client, userId) = await ReceptionistAsync();

        var response = await client.GetAsync(ListPage);
        await client.GetStringAsync(ListPage);

        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var audits = Audits(userId, AuditAction.FollowUpsViewed);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a =>
        {
            Assert.StartsWith("Viewed open follow-ups (", a.Summary);
            Assert.DoesNotContain(f.PatientName, a.Summary);
            Assert.DoesNotContain(f.Note!, a.Summary);
            Assert.Null(a.TargetUserId);
        });
        Assert.Equal("Follow-ups viewed", AuditService.Label(AuditAction.FollowUpsViewed));
    }

    // ================= The Book page =================

    [Fact]
    public async Task BookPage_DefaultsToOriginalPractitioner_AndDueByDay_WithFreeSlots_SameFacilityOnly()
    {
        var s = Scenario();
        var colleague = AddPractitioner(s.FacilityId);
        var inactive = AddPractitioner(s.FacilityId, isActive: false);
        var elsewhere = AddPractitioner(AddFacility());
        var f = await AddFollowUpAsync(s, Day);
        var (client, _) = await ReceptionistAsync();

        var html = await client.GetStringAsync(BookPage(f.Id));

        Assert.Matches($"<option value=\"{s.PractitionerId}\" selected=\"selected\">", html);
        Assert.Contains($"<option value=\"{colleague.Id}\">", html);
        Assert.DoesNotContain($"<option value=\"{inactive.Id}\"", html);
        Assert.DoesNotContain($"<option value=\"{elsewhere.Id}\"", html);
        Assert.Matches($"id=\"book-date\"[^>]*value=\"{Day:yyyy-MM-dd}\"", html);
        Assert.Contains($"value=\"{Slot(8, 0)}\"", html);
        Assert.Contains($"value=\"{Slot(9, 40)}\"", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
        Assert.Contains("<label for=\"book-practitioner\"", html);
        Assert.Contains("<label for=\"book-date\"", html);
    }

    [Fact]
    public async Task BookPage_ForAnOverdueFollowUp_DefaultsToToday()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, ClinicToday.AddDays(-3));
        var (client, _) = await ReceptionistAsync();

        var html = await client.GetStringAsync(BookPage(f.Id));

        Assert.Matches($"id=\"book-date\"[^>]*value=\"{ClinicToday:yyyy-MM-dd}\"", html);
        Assert.Contains(">Overdue<", html);
    }

    [Fact]
    public async Task UnknownFollowUp_Returns404()
    {
        var (client, _) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(ListPage));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(BookPage(999999))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(BookPage(999999), Form(1, Slot(8, 0), token))).StatusCode);
    }

    // ================= Booking =================

    [Fact]
    public async Task Booking_CreatesTheAppointment_MarksTheFollowUpBooked_AndAudits()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day, note: "Synthetic booking note " + Suffix());
        var (client, userId) = await ReceptionistAsync();

        var response = await PostBookAsync(client, f.Id, s.PractitionerId, Slot(9, 0));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(ListPage, response.Headers.Location!.OriginalString);

        var saved = FollowUp(f.Id);
        Assert.Equal(FollowUpStatuses.Booked, saved.Status);
        var appointment = WithDb(db => db.Appointments.AsNoTracking().Single(a => a.Id == saved.BookedAppointmentId));
        Assert.Equal(f.PatientId, appointment.PatientId);
        Assert.Equal(s.PractitionerId, appointment.PractitionerId);
        Assert.Equal(Day.ToDateTime(new TimeOnly(9, 0)), appointment.StartTime);
        Assert.Equal(AppointmentStatuses.Scheduled, appointment.Status);

        var audit = Assert.Single(Audits(userId, AuditAction.FollowUpBooked));
        Assert.Equal(f.PatientUserId, audit.TargetUserId);
        Assert.Equal($"Follow-up {f.Id} booked as appointment {appointment.Id} on {Day:yyyy-MM-dd} 09:00", audit.Summary);
        Assert.DoesNotContain(f.Note!, audit.Summary);
        Assert.DoesNotContain(f.PatientName, audit.Summary);
        Assert.Equal("Follow-up booked", AuditService.Label(AuditAction.FollowUpBooked));

        // Back on the list: the message once, and the follow-up is gone from it.
        var html = await client.GetStringAsync(ListPage);
        Assert.Contains("Follow-up booked for", html);
        Assert.DoesNotContain($"id=\"followup-{f.Id}\"", html);
    }

    [Fact]
    public async Task Booking_WithAnotherPractitionerAtTheSameFacility_Works()
    {
        var s = Scenario();
        var colleague = AddPractitioner(s.FacilityId);
        var f = await AddFollowUpAsync(s, Day);
        var (client, _) = await ReceptionistAsync();

        await PostBookAsync(client, f.Id, colleague.Id, Slot(8, 20));

        var saved = FollowUp(f.Id);
        Assert.Equal(FollowUpStatuses.Booked, saved.Status);
        Assert.Equal(colleague.Id, WithDb(db => db.Appointments.Single(a => a.Id == saved.BookedAppointmentId).PractitionerId));
    }

    [Fact]
    public async Task TakenSlot_IsRefused_WithAMessage_AndTheFollowUpStaysOpen()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day);
        var someoneElse = await AddPatientAsync();
        AddAppointment(someoneElse.Id, s.PractitionerId, Day.ToDateTime(new TimeOnly(8, 40)), AppointmentStatuses.Scheduled);
        var (client, userId) = await ReceptionistAsync();
        var appointmentsBefore = AppointmentCount(f.PatientId);

        var response = await PostBookAsync(client, f.Id, s.PractitionerId, Slot(8, 40));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"book-error\"", await response.Content.ReadAsStringAsync());
        Assert.Equal(FollowUpStatuses.Open, FollowUp(f.Id).Status);
        Assert.Null(FollowUp(f.Id).BookedAppointmentId);
        Assert.Equal(appointmentsBefore, AppointmentCount(f.PatientId));
        Assert.Empty(Audits(userId, AuditAction.FollowUpBooked));
    }

    [Fact]
    public async Task AlreadyBooked_IsRefused_AndBooksNothing()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day);
        var (client, _) = await ReceptionistAsync();
        await PostBookAsync(client, f.Id, s.PractitionerId, Slot(8, 0));
        var first = FollowUp(f.Id).BookedAppointmentId;
        var appointmentsBefore = AppointmentCount(f.PatientId);

        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(ListPage));
        var response = await client.PostAsync(BookPage(f.Id), Form(s.PractitionerId, Slot(9, 20), token));

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(FollowUpBookingService.AlreadyBookedMessage, html);
        Assert.Contains("Already handled", html);
        Assert.Equal(first, FollowUp(f.Id).BookedAppointmentId);
        Assert.Equal(appointmentsBefore, AppointmentCount(f.PatientId));
    }

    [Fact]
    public async Task PractitionerAtAnotherFacility_IsRefused()
    {
        var s = Scenario();
        var elsewhere = AddPractitioner(AddFacility());
        var f = await AddFollowUpAsync(s, Day);
        var (client, _) = await ReceptionistAsync();
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(BookPage(f.Id)));

        var response = await client.PostAsync(BookPage(f.Id), Form(elsewhere.Id, Slot(8, 0), token));

        Assert.Contains("same facility as the original appointment", await response.Content.ReadAsStringAsync());
        Assert.Equal(FollowUpStatuses.Open, FollowUp(f.Id).Status);
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day);
        var (client, _) = await ReceptionistAsync();

        var response = await client.PostAsync(BookPage(f.Id), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["practitionerId"] = s.PractitionerId.ToString(),
            ["startTime"] = Slot(8, 0)
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(FollowUpStatuses.Open, FollowUp(f.Id).Status);
    }

    // ================= Who can see and book =================

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day);
        var (reception, _) = await ReceptionistAsync();
        // A real token from a receptionist's page, so only the role check can stop the POST.
        var token = TestUsers.AntiforgeryToken(await reception.GetStringAsync(BookPage(f.Id)));
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        foreach (var response in new[]
                 {
                     await client.GetAsync(ListPage),
                     await client.GetAsync(BookPage(f.Id)),
                     await client.PostAsync(BookPage(f.Id), Form(s.PractitionerId, Slot(8, 0), token))
                 })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
        }
        Assert.Equal(FollowUpStatuses.Open, FollowUp(f.Id).Status);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var s = Scenario();
        var f = await AddFollowUpAsync(s, Day);
        var client = TestUsers.CreateClient(_factory);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Identity/Account/Login"));

        foreach (var response in new[]
                 {
                     await client.GetAsync(ListPage),
                     await client.GetAsync(BookPage(f.Id)),
                     await client.PostAsync(BookPage(f.Id), Form(s.PractitionerId, Slot(8, 0), token))
                 })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
        }
        Assert.Equal(FollowUpStatuses.Open, FollowUp(f.Id).Status);
    }

    // ================= Dashboard and menu =================

    [Fact]
    public async Task ReceptionDashboardAndMenu_LinkToTheList_WithTheOpenCount()
    {
        var s = Scenario();
        await AddFollowUpAsync(s, ClinicToday.AddDays(-1));
        await AddFollowUpAsync(s, ClinicToday.AddDays(5));
        var (client, _) = await ReceptionistAsync();
        var (open, overdue) = WithDb(db => (
            db.FollowUps.Count(f => f.Status == FollowUpStatuses.Open),
            db.FollowUps.Count(f => f.Status == FollowUpStatuses.Open && f.DueBy < ClinicToday)));

        var html = await client.GetStringAsync("/Reception");

        Assert.DoesNotContain("Follow-ups: not part of this prototype yet", html);
        var panel = Regex.Match(html, "<section[^>]*id=\"reception-followups\"[\\s\\S]*?</section>").Value;
        Assert.Contains($"<strong id=\"followups-open-count\">{open}</strong>", panel);
        Assert.Contains($"<strong id=\"followups-overdue-count\">{overdue}</strong>", panel);
        Assert.Contains($"href=\"{ListPage}\"", panel);

        var menu = Regex.Match(html, "<nav class=\"app-nav\"[\\s\\S]*?</nav>").Value;
        Assert.Matches($"href=\"{ListPage}\"[\\s\\S]*?<span>Follow-ups</span>[\\s\\S]*?id=\"nav-followups-count\">{open}<", menu);
    }

    [Fact]
    public async Task OtherRolesMenus_HaveNoFollowUpsLinkOrCount()
    {
        var clinician = await (await TestUsers.SignedInClientAsync(_factory, "Clinician")).GetStringAsync("/Clinician");

        Assert.DoesNotContain($"href=\"{ListPage}\"", clinician);
        Assert.DoesNotContain("nav-followups-count", clinician);
    }

    // ================= Race: someone else books it meanwhile (service level) =================

    // The other receptionist books the follow-up while BookingService is saving our appointment.
    // The re-check spots it: our appointment is cancelled (kept, not deleted).
    [Fact]
    public async Task Race_BookedElsewhereDuringBooking_CancelsOurAppointment()
    {
        var race = RaceSetup.Create();
        race.Interceptor.Arm<Appointment>(race.BookFollowUpElsewhere);

        var outcome = await race.Service.BookAsync(RaceSetup.FollowUpId, RaceSetup.PractitionerId, Slot(9, 0), "race-actor");

        Assert.Equal(FollowUpBookOutcomeKind.BookedByOther, outcome.Kind);
        Assert.Equal(FollowUpBookingService.BookedByOtherMessage, outcome.Message);
        race.AssertOurAppointmentCancelledAndNoAudit();
    }

    // The other booking lands in the gap after the re-check. The Status concurrency token makes
    // our save fail instead of overwriting; again our appointment is cancelled.
    [Fact]
    public async Task Race_BookedElsewhereAfterRecheck_IsCaughtByConcurrencyToken()
    {
        var race = RaceSetup.Create();
        race.Interceptor.Arm<FollowUp>(race.BookFollowUpElsewhere);

        var outcome = await race.Service.BookAsync(RaceSetup.FollowUpId, RaceSetup.PractitionerId, Slot(9, 0), "race-actor");

        Assert.Equal(FollowUpBookOutcomeKind.BookedByOther, outcome.Kind);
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
        public const int FollowUpId = 1;
        public const int PractitionerId = 1;
        private const int OriginalAppointmentId = 1;

        public required DbContextOptions<ApplicationDbContext> Options { get; init; }
        public required OneShotInterceptor Interceptor { get; init; }
        public required FollowUpBookingService Service { get; init; }

        public static RaceSetup Create()
        {
            var interceptor = new OneShotInterceptor();
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase("FollowUpRace-" + Guid.NewGuid())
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
                    Id = 1, FullName = "Race Patient", IdType = "Passport", IdNumber = "RACE0001",
                    DateOfBirth = new DateOnly(1990, 1, 15), ApplicationUserId = "race-user"
                });
                seed.Appointments.Add(new Appointment
                {
                    Id = OriginalAppointmentId, PatientId = 1, PractitionerId = PractitionerId,
                    StartTime = new DateTime(2026, 1, 5, 9, 0, 0), EndTime = new DateTime(2026, 1, 5, 9, 20, 0),
                    Status = AppointmentStatuses.Completed
                });
                seed.FollowUps.Add(new FollowUp
                {
                    Id = FollowUpId, AppointmentId = OriginalAppointmentId, DueBy = Day,
                    Note = "Synthetic race note", CreatedByUserId = "race-clinician"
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
                Service = new FollowUpBookingService(db, slots, booking, new AuditService(db), clock)
            };
        }

        // "The other receptionist": a separate context saves the follow-up as Booked.
        public void BookFollowUpElsewhere()
        {
            using var other = new ApplicationDbContext(Options);
            other.FollowUps.Single(f => f.Id == FollowUpId).Status = FollowUpStatuses.Booked;
            other.SaveChanges();
        }

        public void AssertOurAppointmentCancelledAndNoAudit()
        {
            using var check = new ApplicationDbContext(Options);
            var ours = Assert.Single(check.Appointments.Where(a => a.Id != OriginalAppointmentId).ToList());   // kept, not deleted
            Assert.Equal(AppointmentStatuses.Cancelled, ours.Status);
            var followUp = check.FollowUps.Single();
            Assert.Equal(FollowUpStatuses.Booked, followUp.Status);
            Assert.NotEqual(ours.Id, followUp.BookedAppointmentId);   // never linked to the cancelled one
            Assert.Empty(check.AuditEntries.ToList());
        }
    }

    // ================= Helpers =================

    private sealed record Setup(int FacilityId, int PractitionerId, string PractitionerName, string ClinicianUserId);
    private sealed record PatientInfo(int Id, string Name, string UserId);
    private sealed record FollowUpInfo(int Id, string PatientName, int PatientId, string PatientUserId, DateOnly DueBy, string? Note);
    private sealed record PractitionerInfo(int Id, string Name);

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string Row(string table, int id) =>
        Regex.Match(table, $"<tr id=\"followup-{id}\"[\\s\\S]*?</tr>").Value;

    private T WithDb<T>(Func<ApplicationDbContext, T> query)
    {
        using var scope = _factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private FollowUp FollowUp(int id) => WithDb(db => db.FollowUps.AsNoTracking().Single(f => f.Id == id));

    private int AppointmentCount(int patientId) =>
        WithDb(db => db.Appointments.Count(a => a.PatientId == patientId && a.Status != AppointmentStatuses.Cancelled));

    private List<AuditEntry> Audits(string actorUserId, AuditAction action) =>
        WithDb(db => db.AuditEntries.Where(a => a.ActorUserId == actorUserId && a.Action == action).OrderBy(a => a.Id).ToList());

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
            return new PatientInfo(p.Id, name, p.ApplicationUserId);
        });
    }

    private int AddAppointment(int patientId, int practitionerId, DateTime start, string status) => WithDb(db =>
    {
        var appointment = new Appointment
        {
            PatientId = patientId,
            PractitionerId = practitionerId,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = status
        };
        db.Appointments.Add(appointment);
        db.SaveChanges();
        return appointment.Id;
    });

    // A new patient with an attended appointment last month, and a follow-up on it.
    private async Task<FollowUpInfo> AddFollowUpAsync(Setup s, DateOnly dueBy, string status = FollowUpStatuses.Open, string? note = null)
    {
        var patient = await AddPatientAsync();
        var appointmentId = AddAppointment(patient.Id, s.PractitionerId, DateTime.Today.AddDays(-30).AddHours(9), AppointmentStatuses.Completed);
        var id = WithDb(db =>
        {
            var f = new FollowUp
            {
                AppointmentId = appointmentId,
                DueBy = dueBy,
                Note = note,
                Status = status,
                CreatedByUserId = s.ClinicianUserId
            };
            db.FollowUps.Add(f);
            db.SaveChanges();
            return f.Id;
        });
        return new FollowUpInfo(id, patient.Name, patient.Id, patient.UserId, dueBy, note);
    }

    private static FormUrlEncodedContent Form(int practitionerId, string startTime, string token) =>
        new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["practitionerId"] = practitionerId.ToString(),
            ["startTime"] = startTime
        });

    private static async Task<HttpResponseMessage> PostBookAsync(HttpClient client, int followUpId, int practitionerId, string startTime)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(BookPage(followUpId)));
        return await client.PostAsync(BookPage(followUpId), Form(practitionerId, startTime, token));
    }
}
