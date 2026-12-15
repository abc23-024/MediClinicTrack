using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class AppointmentRequestCancelTests : IClassFixture<TestAppFactory>
{
    private const string Form = "/AppointmentRequests/Create";
    private const string MyRequests = "/AppointmentRequests";
    private const string CancelPage = "/AppointmentRequests/Cancel?reference=";
    private readonly TestAppFactory _factory;

    public AppointmentRequestCancelTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task Patient_CanCancelOwnPendingRequest_AfterConfirming()
    {
        var (client, email) = await SignedInPatientAsync();
        var reference = await SubmitRequestAsync(client, email);

        var confirmPage = await client.GetAsync(CancelPage + reference);

        Assert.Equal(HttpStatusCode.OK, confirmPage.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(reference));

        var response = await PostCancelAsync(client, reference);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Cancelled, StatusOf(reference));
        Assert.DoesNotContain("Cancel?reference=" + reference, await client.GetStringAsync(MyRequests));
    }

    [Fact]
    public async Task Cancelling_WritesOneAuditEntry()
    {
        var (client, email) = await SignedInPatientAsync();
        var reference = await SubmitRequestAsync(client, email);

        await PostCancelAsync(client, reference);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userId = db.Users.Single(u => u.Email == email).Id;
        var entry = Assert.Single(db.AuditEntries.AsNoTracking()
            .Where(a => a.Summary.Contains(reference))
            .ToList());
        Assert.Equal(AuditAction.RequestCancelled, entry.Action);
        Assert.Equal(userId, entry.ActorUserId);
        Assert.Equal($"Patient cancelled request {reference}", entry.Summary);
    }

    [Fact]
    public async Task Patient_CannotCancelAnotherPatientsRequest()
    {
        var (clientA, _) = await SignedInPatientAsync();
        var (clientB, emailB) = await SignedInPatientAsync();
        var referenceB = await SubmitRequestAsync(clientB, emailB);

        var page = await clientA.GetAsync(CancelPage + referenceB);
        var post = await PostCancelAsync(clientA, referenceB);

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(referenceB));
    }

    [Theory]
    [InlineData(AppointmentRequestStatuses.Confirmed)]
    [InlineData(AppointmentRequestStatuses.Declined)]
    [InlineData(AppointmentRequestStatuses.Cancelled)]
    public async Task RequestThatIsNotPending_CannotBeCancelled(string status)
    {
        var (client, email) = await SignedInPatientAsync();
        var reference = await SubmitRequestAsync(client, email);
        SetStatus(reference, status);

        var page = await client.GetAsync(CancelPage + reference);
        var post = await PostCancelAsync(client, reference);

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Equal(status, StatusOf(reference));
        Assert.Contains("was not cancelled because it has changed", await client.GetStringAsync(MyRequests));
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(CancelPage + "MCT-TEST");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Identity/Account/AccessDenied", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task SignedOutVisitor_IsSentToLogin()
    {
        var client = TestUsers.CreateClient(_factory);

        var response = await client.GetAsync(CancelPage + "MCT-TEST");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Identity/Account/Login", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task PostWithoutAntiForgeryToken_IsRejected()
    {
        var (client, email) = await SignedInPatientAsync();
        var reference = await SubmitRequestAsync(client, email);

        var response = await client.PostAsync(CancelPage + reference,
            new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AppointmentRequestStatuses.Pending, StatusOf(reference));
    }

    private async Task<(HttpClient Client, string Email)> SignedInPatientAsync()
    {
        var email = await TestUsers.CreatePatientAsync(_factory, "Synthetic Patient",
            "TEST" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant());
        var client = TestUsers.CreateClient(_factory);
        var login = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return (client, email);
    }

    private async Task<string> SubmitRequestAsync(HttpClient client, string email)
    {
        var facilityId = AddFacility();
        var date = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)).DateTime).AddDays(5);
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Form));
        var response = await client.PostAsync(Form, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FacilityId"] = facilityId.ToString(),
            ["TargetDate"] = date.ToString("yyyy-MM-dd"),
            ["Reason"] = "Synthetic request to cancel",
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AppointmentRequests.AsNoTracking()
            .Where(r => r.Patient.ApplicationUser.Email == email)
            .Select(r => r.TrackingReference)
            .Single();
    }

    private static async Task<HttpResponseMessage> PostCancelAsync(HttpClient client, string reference)
    {
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync(Form));
        return await client.PostAsync(CancelPage + reference, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));
    }

    private int AddFacility()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var facility = new Facility
        {
            Name = "Synthetic Clinic " + Guid.NewGuid().ToString("N")[..6],
            Location = "Test Location",
            IsActive = true
        };
        db.Facilities.Add(facility);
        db.SaveChanges();
        return facility.Id;
    }

    private string StatusOf(string reference)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.AppointmentRequests.AsNoTracking()
            .Single(r => r.TrackingReference == reference)
            .Status;
    }

    private void SetStatus(string reference, string status)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AppointmentRequests.Single(r => r.TrackingReference == reference).Status = status;
        db.SaveChanges();
    }
}




