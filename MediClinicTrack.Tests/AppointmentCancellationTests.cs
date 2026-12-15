using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class AppointmentCancellationTests(TestAppFactory factory) : IClassFixture<TestAppFactory>
{
    private static string Page(int id) => $"/Reception/Appointments/{id}/Cancel";
    private sealed record Scenario(int Id, int? RequestId, string Email, string UserId, string Reference, DateOnly Day, string Facility);

    private async Task<Scenario> Seed(string status = AppointmentStatuses.Scheduled, bool past = false, bool linked = true)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var email = await TestUsers.CreatePatientAsync(factory, "Synthetic Cancellation Patient", suffix);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = db.Patients.Include(p => p.ApplicationUser).Single(p => p.ApplicationUser.Email == email);
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2)).AddDays(past ? -2 : 14);
        var facility = new Facility { Name = "Cancellation Clinic " + suffix, Location = "Test", IsActive = true };
        var practitioner = new Practitioner { FullName = "Synthetic Practitioner", Facility = facility, IsActive = true };
        db.Practitioners.Add(practitioner);
        db.SaveChanges();
        db.WorkingHours.Add(new WorkingHours { PractitionerId = practitioner.Id, DayOfWeek = day.DayOfWeek,
            StartTime = TimeSpan.FromHours(9), EndTime = TimeSpan.FromHours(9).Add(TimeSpan.FromMinutes(20)), SlotLengthMinutes = 20 });
        var reference = "MCT-" + suffix;
        var request = linked ? new AppointmentRequest { PatientId = patient.Id, FacilityId = facility.Id,
            TargetDate = day, TrackingReference = reference, Reason = "Synthetic reason", Status = AppointmentRequestStatuses.Confirmed } : null;
        var start = day.ToDateTime(new TimeOnly(9, 0));
        var appointment = new Appointment { PatientId = patient.Id, PractitionerId = practitioner.Id,
            StartTime = start, EndTime = start.AddMinutes(20), Status = status, AppointmentRequest = request };
        db.Appointments.Add(appointment);
        db.SaveChanges();
        return new(appointment.Id, request?.Id, email, patient.ApplicationUserId, reference, day, facility.Name);
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, int id, string reason, string? token = null)
    {
        var fields = new Dictionary<string, string> { ["Input.AppointmentId"] = id.ToString(), ["Input.Reason"] = reason };
        if (token is not null) fields["__RequestVerificationToken"] = token;
        return client.PostAsync(Page(id), new FormUrlEncodedContent(fields));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReceptionCancellation_ReleasesSlotAndWritesOnePrivateAudit(bool linked)
    {
        var s = await Seed(linked: linked);
        var client = await TestUsers.SignedInClientAsync(factory, "Receptionist");
        var schedule = $"/Reception/Schedule?date={s.Day:yyyy-MM-dd}";
        Assert.Contains(Page(s.Id), await client.GetStringAsync(schedule));
        var html = await client.GetStringAsync(Page(s.Id));
        Assert.Contains("id=\"app-sidebar\"", html);
        var response = await Post(client, s.Id, CancellationReasons.PatientRequested, TestUsers.AntiforgeryToken(html));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var board = await client.GetStringAsync(schedule);
        Assert.Contains("Appointment cancelled successfully.", board);
        Assert.DoesNotContain(Page(s.Id), board);
        var card = System.Text.RegularExpressions.Regex.Matches(board, "<details\\b.*?</details>", System.Text.RegularExpressions.RegexOptions.Singleline)
            .Cast<System.Text.RegularExpressions.Match>().Single(m => m.Value.Contains(s.Facility)).Value;
        Assert.Contains("slot slot-free", card);
        Assert.DoesNotContain("slot slot-booked", card);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = db.Appointments.Single(a => a.Id == s.Id);
        Assert.Equal(AppointmentStatuses.Cancelled, saved.Status);
        Assert.Equal(CancellationReasons.PatientRequested, saved.CancellationReason);
        var slots = scope.ServiceProvider.GetRequiredService<MediClinicTrack.Services.SlotService>();
        Assert.Contains(await slots.GetDailySlotsAsync(saved.PractitionerId, s.Day), slot => slot.StartTime == saved.StartTime && slot.Status == SlotStatus.Free);
        var audit = Assert.Single(db.AuditEntries.Where(a => a.Action == AuditAction.AppointmentCancelled && a.TargetUserId == s.UserId));
        Assert.Equal($"Appointment #{s.Id} cancelled.", audit.Summary);
        if (linked)
        {
            Assert.Equal(AppointmentRequestStatuses.Cancelled, db.AppointmentRequests.Single(r => r.Id == s.RequestId).Status);
            var patient = TestUsers.CreateClient(factory);
            Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(patient, s.Email, TestUsers.Password)).StatusCode);
            var requests = await patient.GetStringAsync("/AppointmentRequests");
            Assert.Contains(s.Reference, requests);
            Assert.Contains("Cancelled", requests);
        }
    }

    [Theory]
    [InlineData(AppointmentStatuses.Scheduled, true)]
    [InlineData(AppointmentStatuses.Completed, false)]
    [InlineData(AppointmentStatuses.Missed, false)]
    [InlineData(AppointmentStatuses.Cancelled, false)]
    public async Task IneligibleAppointment_IsRefused(string status, bool past)
    {
        var s = await Seed(status, past);
        var eligible = await Seed();
        var client = await TestUsers.SignedInClientAsync(factory, "Receptionist");
        Assert.Contains("Appointment unavailable for cancellation", await client.GetStringAsync(Page(s.Id)));
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(eligible.Id)));
        Assert.Equal(HttpStatusCode.OK, (await Post(client, s.Id, CancellationReasons.PatientRequested, token)).StatusCode);
        AssertUnchanged(s, status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Unapproved free text")]
    public async Task InvalidReason_IsRefused(string reason)
    {
        var s = await Seed();
        var client = await TestUsers.SignedInClientAsync(factory, "Receptionist");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Page(s.Id)));
        Assert.Equal(HttpStatusCode.OK, (await Post(client, s.Id, reason, token)).StatusCode);
        AssertUnchanged(s, AppointmentStatuses.Scheduled);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    [InlineData(null)]
    public async Task Unauthorized_GetAndPostAreRefused(string? role)
    {
        var s = await Seed();
        var client = role is null ? TestUsers.CreateClient(factory) : await TestUsers.SignedInClientAsync(factory, role);
        foreach (var response in new[] { await client.GetAsync(Page(s.Id)), await Post(client, s.Id, CancellationReasons.PatientRequested) })
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains(role is null ? "/Identity/Account/Login" : "/Identity/Account/AccessDenied", response.Headers.Location!.ToString());
        }
        AssertUnchanged(s, AppointmentStatuses.Scheduled);
    }

    [Fact]
    public async Task MissingAntiforgery_IsRejected()
    {
        var s = await Seed();
        var client = await TestUsers.SignedInClientAsync(factory, "Receptionist");
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, s.Id, CancellationReasons.PatientRequested)).StatusCode);
        AssertUnchanged(s, AppointmentStatuses.Scheduled);
    }

    private void AssertUnchanged(Scenario s, string status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = db.Appointments.Single(a => a.Id == s.Id);
        Assert.Equal(status, saved.Status);
        Assert.Null(saved.CancellationReason);
        Assert.Empty(db.AuditEntries.Where(a => a.Action == AuditAction.AppointmentCancelled && a.TargetUserId == s.UserId));
    }
}
