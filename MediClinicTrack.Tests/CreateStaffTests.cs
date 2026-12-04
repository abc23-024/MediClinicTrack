using System.Net;
using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// /Admin/CreateStaff: only an Admin can create staff accounts. Names are synthetic.
public class CreateStaffTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Admin/CreateStaff";
    private const string Domain = "@mediclinictrack.co.bw";
    private readonly TestAppFactory _factory;

    public CreateStaffTests(TestAppFactory factory) => _factory = factory;

    // A made-up surname of letters only, different in every test (tests share one database).
    private static string NewSurname() =>
        "Test" + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(8).ToArray());

    private static Dictionary<string, string> Form(string role, string surname, string firstName = "Kagiso", string title = "") => new()
    {
        ["Title"] = title,
        ["FirstName"] = firstName,
        ["Surname"] = surname,
        ["Role"] = role
    };

    private async Task<HttpClient> AdminAsync()
    {
        foreach (var role in new[] { "Patient", "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(_factory, role);
        return await TestUsers.SignedInClientAsync(_factory, "Admin");
    }

    private async Task<ApplicationUser?> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
    }

    // ---------- Who can open the page ----------

    [Fact]
    public async Task Admin_CanOpenForm_WithNoPasswordFields()
    {
        var html = await (await AdminAsync()).GetStringAsync(Page);

        Assert.Contains("<label class=\"form-label\" for=\"FirstName\">First name</label>", html);
        Assert.Contains("<label class=\"form-label\" for=\"Surname\">Surname</label>", html);
        Assert.DoesNotContain("<option value=\"Patient\">", html);
        Assert.DoesNotContain("type=\"password\"", html);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    public async Task OtherRoles_AreRefused(string role)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var response = await client.GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(Page);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---------- Creating accounts ----------

    [Fact]
    public async Task Clinician_GetsDrPlusSurnameEmail_NameClaims_AndNoPassword()
    {
        var surname = NewSurname();
        var email = "dr" + surname.ToLowerInvariant() + Domain;

        var response = await StaffFlow.PostFormAsync(await AdminAsync(), Page, Form("Clinician", surname, title: "Dr"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Admin/SetupLink/", response.Headers.Location!.OriginalString);

        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.True(user!.MustChangePassword);
        Assert.False(await users.HasPasswordAsync(user));        // they choose it via the link
        Assert.Equal(new[] { "Clinician" }, await users.GetRolesAsync(user));

        var claims = await users.GetClaimsAsync(user);
        Assert.Contains(claims, c => c.Type == ClaimTypes.GivenName && c.Value == "Kagiso");
        Assert.Contains(claims, c => c.Type == ClaimTypes.Surname && c.Value == surname);
        Assert.Contains(claims, c => c.Type == StaffNames.TitleClaim && c.Value == "Dr");
    }

    [Theory]
    [InlineData("Receptionist")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task OtherStaff_GetFirstInitialPlusSurnameEmail(string role)
    {
        var surname = NewSurname();

        await StaffFlow.PostFormAsync(await AdminAsync(), Page, Form(role, surname, firstName: "Neo"));

        var user = await FindAsync("n" + surname.ToLowerInvariant() + Domain);
        Assert.NotNull(user);
    }

    [Fact]
    public async Task SameName_GetsANumberAdded()
    {
        var surname = NewSurname();
        var admin = await AdminAsync();

        await StaffFlow.PostFormAsync(admin, Page, Form("Clinician", surname));
        await StaffFlow.PostFormAsync(admin, Page, Form("Clinician", surname));

        Assert.NotNull(await FindAsync("dr" + surname.ToLowerInvariant() + Domain));
        Assert.NotNull(await FindAsync("dr" + surname.ToLowerInvariant() + "2" + Domain));
    }

    [Fact]
    public async Task AfterCreating_AdminSeesTheOneTimeLink_OnlyOnce()
    {
        var admin = await AdminAsync();
        var created = await StaffFlow.PostFormAsync(admin, Page, Form("Receptionist", NewSurname()));
        var setupPage = created.Headers.Location!.OriginalString;

        var first = await admin.GetStringAsync(setupPage);
        Assert.Contains("/Identity/Account/SetPassword?userId=", first);
        Assert.Contains("Copy link", first);

        var reload = await admin.GetStringAsync(setupPage);
        Assert.DoesNotContain("/Identity/Account/SetPassword?userId=", reload);
        Assert.Contains("Make a new link", reload);
    }

    [Fact]
    public async Task Dashboard_ShowsStaffName_AndPasswordLinkButton()
    {
        var surname = NewSurname();
        var admin = await AdminAsync();
        await StaffFlow.PostFormAsync(admin, Page, Form("Manager", surname, firstName: "Lesedi", title: "Ms"));

        var html = await admin.GetStringAsync("/Admin");

        Assert.Contains($"Ms Lesedi {surname}", html);
        Assert.Contains($"Password link<span class=\"visually-hidden\"> for l{surname.ToLowerInvariant()}{Domain}</span>", html);
    }

    [Fact]
    public async Task PatientRole_IsRejected_EvenIfSentByHand()
    {
        var surname = NewSurname();

        var response = await StaffFlow.PostFormAsync(await AdminAsync(), Page, Form("Patient", surname));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Choose a staff role from the list.", await response.Content.ReadAsStringAsync());
        Assert.Null(await FindAsync("k" + surname.ToLowerInvariant() + Domain));
    }

    [Fact]
    public async Task NameWithDigits_IsRejected()
    {
        var response = await StaffFlow.PostFormAsync(await AdminAsync(), Page, Form("Clinician", "Smith2"));

        Assert.Contains("Use letters, spaces, hyphens or apostrophes only.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownTitle_IsRejected()
    {
        var response = await StaffFlow.PostFormAsync(await AdminAsync(), Page, Form("Clinician", NewSurname(), title: "Sir"));

        Assert.Contains("Choose a title from the list.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EmptyForm_ShowsAnErrorForEachRequiredField()
    {
        var response = await StaffFlow.PostFormAsync(await AdminAsync(), Page, new Dictionary<string, string>());

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Enter the first name.", html);
        Assert.Contains("Enter the surname.", html);
        Assert.Contains("Choose a role.", html);
    }

    [Fact]
    public async Task OtherRole_CannotPostTheForm()
    {
        var surname = NewSurname();
        var manager = await TestUsers.SignedInClientAsync(_factory, "Manager");

        var response = await manager.PostAsync(Page, new FormUrlEncodedContent(Form("Admin", surname)));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(await FindAsync("k" + surname.ToLowerInvariant() + Domain));
    }

    // ---------- Email rule (no web request needed) ----------

    [Theory]
    [InlineData("Clinician", "Kagiso", "Micheals", "drmicheals")]
    [InlineData("Receptionist", "Kagiso", "Micheals", "kmicheals")]
    [InlineData("Manager", "Émile", "O'Brien-Smith", "eobriensmith")]
    [InlineData("Clinician", "Ana", "van der Berg", "drvanderberg")]
    public void EmailLocalPart_FollowsTheAgreedFormat(string role, string first, string surname, string expected)
    {
        Assert.Equal(expected, StaffNames.EmailLocalPart(role, first, surname));
    }
}

// Shared steps for the create-staff and set-password tests.
public static class StaffFlow
{
    // GETs the form for its anti-forgery token, then posts the fields.
    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string page, Dictionary<string, string> form)
    {
        var get = await client.GetAsync(page);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        form["__RequestVerificationToken"] = TestUsers.AntiforgeryToken(await get.Content.ReadAsStringAsync());
        return await client.PostAsync(page, new FormUrlEncodedContent(form));
    }

    // Creates a staff account through the Admin page and returns its email and set-password link.
    public static async Task<(string Email, string Link, string SetupPage)> CreateWithLinkAsync(
        HttpClient admin, string role, string surname)
    {
        var created = await PostFormAsync(admin, "/Admin/CreateStaff", new Dictionary<string, string>
        {
            ["FirstName"] = "Kagiso",
            ["Surname"] = surname,
            ["Role"] = role
        });
        var setupPage = created.Headers.Location!.OriginalString;
        var html = await admin.GetStringAsync(setupPage);
        return (ReadEmail(html), ReadLink(html), setupPage);
    }

    public static string ReadLink(string setupPageHtml)
    {
        var match = System.Text.RegularExpressions.Regex.Match(setupPageHtml, "id=\"setup-link\" class=\"form-control\" value=\"([^\"]+)\"");
        Assert.True(match.Success, "No set-password link on the page.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string ReadEmail(string setupPageHtml)
    {
        var match = System.Text.RegularExpressions.Regex.Match(setupPageHtml, "id=\"staff-email\">([^<]+)<");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    // Opens the link as the (signed-out) staff member and submits a new password.
    public static async Task<HttpResponseMessage> SetPasswordAsync(HttpClient client, string link, string password)
    {
        var page = await client.GetStringAsync(link);
        return await client.PostAsync(link, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Password"] = password,
            ["Input.ConfirmPassword"] = password,
            ["__RequestVerificationToken"] = TestUsers.AntiforgeryToken(page)
        }));
    }
}
