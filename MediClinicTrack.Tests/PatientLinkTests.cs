using System.Net;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// Patients set their own password through a one-time link the Receptionist sends them:
// /Reception/PatientLink/{id} (Receptionist only), then /Identity/Account/SetPassword.
// All values are synthetic.
public class PatientLinkTests : IClassFixture<TestAppFactory>
{
    private const string NewPassword = "Patient-Chosen-Pass-77";
    private readonly TestAppFactory _factory;

    public PatientLinkTests(TestAppFactory factory) => _factory = factory;

    private async Task<HttpClient> ReceptionistAsync()
    {
        await TestUsers.EnsureRoleAsync(_factory, "Patient");
        return await TestUsers.SignedInClientAsync(_factory, "Receptionist");
    }

    private async Task<string> IdOfAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;
    }

    // Registers a patient through the real form. Returns their email, the link page address,
    // and the HTML the Receptionist sees straight after registering.
    private static async Task<(string Email, string LinkPage, string Html)> RegisterAsync(HttpClient reception, string idNumber)
    {
        var email = $"patient-{Guid.NewGuid():N}@example.test";
        var response = await StaffFlow.PostFormAsync(reception, "/Reception/Register", new Dictionary<string, string>
        {
            ["FullName"] = "Test Patient Link",
            ["IdType"] = "Passport",
            ["IdNumber"] = idNumber,
            ["DateOfBirth"] = "1990-01-15",
            ["MobileNumber"] = "",
            ["Email"] = email
        });
        var linkPage = response.Headers.Location!.OriginalString;
        return (email, linkPage, await reception.GetStringAsync(linkPage));
    }

    private static string NewIdNumber() => "TEST" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // ---------- Who can open the link page ----------

    [Fact]
    public async Task Receptionist_SeesLinkOnce_RightAfterRegistering()
    {
        var reception = await ReceptionistAsync();
        var idNumber = NewIdNumber();

        var (email, linkPage, html) = await RegisterAsync(reception, idNumber);

        Assert.Contains("is registered. Send them the link below", html);
        Assert.Contains("Test Patient Link", html);
        Assert.Contains("<a class=\"back-button\" aria-label=\"Back to reception dashboard\" title=\"Back to reception dashboard\" data-back-button href=\"/Reception\">", html);
        Assert.Contains(email, html);
        Assert.StartsWith("https://localhost/Identity/Account/SetPassword?userId=", StaffFlow.ReadLink(html));
        Assert.Contains("Send it only to the patient", html);
        Assert.DoesNotContain(idNumber, html);   // the ID number is never shown on this page

        // Reloading hides the link: it is shown only once.
        Assert.DoesNotContain("id=\"setup-link\"", await reception.GetStringAsync(linkPage));
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var (_, linkPage, _) = await RegisterAsync(await ReceptionistAsync(), NewIdNumber());
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(linkPage);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var (_, linkPage, _) = await RegisterAsync(await ReceptionistAsync(), NewIdNumber());

        var response = await TestUsers.CreateClient(_factory).GetAsync(linkPage);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Receptionist_CannotMakeALinkForAStaffAccount()
    {
        var reception = await ReceptionistAsync();
        var staffId = await IdOfAsync(await TestUsers.CreateAsync(_factory, "Clinician"));

        Assert.Equal(HttpStatusCode.NotFound, (await reception.GetAsync($"/Reception/PatientLink/{staffId}")).StatusCode);

        // Posting directly (with a valid form token from another page) makes no link either.
        var token = TestUsers.AntiforgeryToken(await reception.GetStringAsync("/Reception/Register"));
        var post = await reception.PostAsync($"/Reception/NewPatientLink/{staffId}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.NotFound, (await reception.GetAsync(post.Headers.Location!.OriginalString)).StatusCode);
    }

    // ---------- Using the link ----------

    [Fact]
    public async Task Patient_SetsPasswordWithLink_ThenLogsIn()
    {
        var (email, _, html) = await RegisterAsync(await ReceptionistAsync(), NewIdNumber());
        var link = StaffFlow.ReadLink(html);
        var patient = TestUsers.CreateClient(_factory);

        var page = await patient.GetStringAsync(link);
        Assert.Contains("Patient account activation", page);
        Assert.DoesNotContain("Staff account activation", page);

        var set = await StaffFlow.SetPasswordAsync(patient, link, NewPassword);
        Assert.Equal("/Identity/Account/Login", set.Headers.Location!.OriginalString);
        Assert.Contains("Log in with your email and new password.", await patient.GetStringAsync("/Identity/Account/Login"));

        var login = await TestUsers.LogInAsync(patient, email, NewPassword);
        Assert.Equal("/Dashboard", login.Headers.Location!.OriginalString);
        // Not sent to Change password: setting it through the link cleared MustChangePassword.
        // (/Dashboard now forwards patients to /Patient, US05 5.4.)
        Assert.Equal("/Patient", (await patient.GetAsync("/Dashboard")).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await patient.GetAsync("/Patient")).StatusCode);
    }

    [Fact]
    public async Task BeforeUsingTheLink_PatientCannotLogIn()
    {
        var (email, _, _) = await RegisterAsync(await ReceptionistAsync(), NewIdNumber());

        // There is no password yet, so no password works.
        var login = await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, TestUsers.Password);

        Assert.NotEqual("/Dashboard", login.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task NewLink_CancelsTheOldOne()
    {
        var reception = await ReceptionistAsync();
        var (_, linkPage, html) = await RegisterAsync(reception, NewIdNumber());
        var oldLink = StaffFlow.ReadLink(html);

        var token = TestUsers.AntiforgeryToken(await reception.GetStringAsync(linkPage));
        var id = linkPage.Split('/').Last();
        var made = await reception.PostAsync($"/Reception/NewPatientLink/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        var newLink = StaffFlow.ReadLink(await reception.GetStringAsync(made.Headers.Location!.OriginalString));

        Assert.NotEqual(oldLink, newLink);
        Assert.Contains("This link has expired", await TestUsers.CreateClient(_factory).GetStringAsync(oldLink));
        Assert.Contains("Set your password", await TestUsers.CreateClient(_factory).GetStringAsync(newLink));
    }

    [Fact]
    public async Task RegisterForm_HasNoPasswordFields()
    {
        var html = await (await ReceptionistAsync()).GetStringAsync("/Reception/Register");

        Assert.DoesNotContain("type=\"password\"", html);
        Assert.Contains("one-time link", html);
    }
}
