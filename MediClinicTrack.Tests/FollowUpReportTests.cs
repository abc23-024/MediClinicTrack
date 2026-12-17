using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class FollowUpReportTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Manager/Reports/FollowUps";
    private readonly TestAppFactory _factory;

    public FollowUpReportTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task CountsPerPractitioner_AndShowsZeroActivity()
    {
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        db.Facilities.Add(new Facility { Id = 1 });
        db.Practitioners.AddRange(
            new Practitioner { Id = 1, FacilityId = 1, FullName = "A" },
            new Practitioner { Id = 2, FacilityId = 1, FullName = "B" });
        var start = new DateTime(2026, 12, 1, 9, 0, 0);
        for (var id = 1; id <= 3; id++)
            db.Appointments.Add(new Appointment { Id = id, PatientId = 1, PractitionerId = 1,
                StartTime = start, EndTime = start.AddMinutes(20), Status = AppointmentStatuses.Completed });
        db.FollowUps.AddRange(
            FollowUp(1, new DateOnly(2026, 12, 10), FollowUpStatuses.Open),
            FollowUp(2, new DateOnly(2026, 12, 20), FollowUpStatuses.Booked),
            FollowUp(3, new DateOnly(2027, 1, 5), FollowUpStatuses.Open));
        await db.SaveChangesAsync();

        var rows = await new FollowUpReportService(db, new ClinicTime(new Clock()))
            .GetAsync(1, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        Assert.Equal(new FollowUpReportRow("A", 2, 1, 1, 0, 1), rows[0]);
        Assert.Equal(new FollowUpReportRow("B", 0, 0, 0, 0, 0), rows[1]);
    }

    [Fact]
    public async Task Manager_IsAllowed()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Page)).StatusCode);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Receptionist")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Identity/Account/AccessDenied", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task InvalidRange_ShowsNoTable()
    {
        var data = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(
            $"{Page}?facilityId={data.Facility}&from=2026-12-31&to=2026-12-01");

        Assert.Contains("class=\"text-danger\">", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public async Task ZeroActivityPractitioner_CanBeSelected_AndNoPatientDetailsShow()
    {
        var data = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");
        var url = $"{Page}?facilityId={data.Facility}&from=2026-12-01&to=2026-12-31";

        var all = await client.GetStringAsync(url);
        var one = await client.GetStringAsync($"{url}&practitionerId={data.Idle}");

        Assert.Contains("<th scope=\"row\">Busy Practitioner</th>", all);
        Assert.DoesNotContain("Secret Patient", all);
        Assert.DoesNotContain("Secret follow-up note", all);
        Assert.Contains("<th scope=\"row\">Idle Practitioner</th>", one);
        Assert.DoesNotContain("<th scope=\"row\">Busy Practitioner</th>", one);
    }

    [Fact]
    public async Task PractitionerFromAnotherFacility_IsNotShown()
    {
        var data = await SeedAsync();
        var client = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var html = await client.GetStringAsync(
            $"{Page}?facilityId={data.Facility}&from=2026-12-01&to=2026-12-31&practitionerId={data.Elsewhere}");

        Assert.Contains("That practitioner is not at this facility.", html);
        Assert.DoesNotContain("Elsewhere Practitioner", html);
    }

    // Two facilities; one practitioner with a follow-up, one without, one elsewhere.
    private async Task<(int Facility, int Idle, int Elsewhere)> SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var here = new Facility { Name = "Report Clinic " + Guid.NewGuid() };
        var there = new Facility { Name = "Other Clinic " + Guid.NewGuid() };
        var busy = new Practitioner { FullName = "Busy Practitioner", Facility = here, IsActive = true };
        var idle = new Practitioner { FullName = "Idle Practitioner", Facility = here, IsActive = true };
        var elsewhere = new Practitioner { FullName = "Elsewhere Practitioner", Facility = there, IsActive = true };
        var patient = new Patient
        {
            FullName = "Secret Patient",
            IdType = "Passport",
            IdNumber = Guid.NewGuid().ToString("N")[..12],
            DateOfBirth = new DateOnly(1990, 1, 1),
            ApplicationUserId = Guid.NewGuid().ToString()
        };
        db.AddRange(busy, idle, elsewhere, patient);
        await db.SaveChangesAsync();

        var start = new DateTime(2026, 12, 1, 9, 0, 0);
        var appointment = new Appointment
        {
            PatientId = patient.Id,
            PractitionerId = busy.Id,
            StartTime = start,
            EndTime = start.AddMinutes(20),
            Status = AppointmentStatuses.Completed
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();

        var followUp = FollowUp(appointment.Id, new DateOnly(2026, 12, 10), FollowUpStatuses.Open);
        followUp.Note = "Secret follow-up note";
        db.FollowUps.Add(followUp);
        await db.SaveChangesAsync();

        return (here.Id, idle.Id, elsewhere.Id);
    }

    private static FollowUp FollowUp(int appointmentId, DateOnly dueBy, string status) =>
        new() { AppointmentId = appointmentId, DueBy = dueBy, Status = status, CreatedByUserId = "test" };

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    }
}