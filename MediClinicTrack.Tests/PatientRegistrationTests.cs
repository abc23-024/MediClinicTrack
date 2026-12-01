using System.Net;
using MediClinicTrack.Data;
using MediClinicTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// /Reception/Register: only a Receptionist can register a patient. All values are synthetic.
public class PatientRegistrationTests : IClassFixture<TestAppFactory>
{
    private const string Page = "/Reception/Register";
    private readonly TestAppFactory _factory;

    public PatientRegistrationTests(TestAppFactory factory) => _factory = factory;

    private static Dictionary<string, string> ValidForm(string email, string idNumber) => new()
    {
        ["FullName"] = "Test Patient Registration",
        ["IdType"] = "Passport",
        ["IdNumber"] = idNumber,
        ["DateOfBirth"] = "1990-01-15",
        ["MobileNumber"] = "",
        ["Email"] = email
    };

    private static string NewEmail() => $"patient-{Guid.NewGuid():N}@example.test";
    private static string NewIdNumber() => "TEST" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // GETs the form for its anti-forgery token, then posts the fields.
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, Dictionary<string, string> form)
    {
        var page = await client.GetAsync(Page);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        form["__RequestVerificationToken"] = TestUsers.AntiforgeryToken(await page.Content.ReadAsStringAsync());
        return await client.PostAsync(Page, new FormUrlEncodedContent(form));
    }

    private async Task<HttpClient> ReceptionistAsync()
    {
        await TestUsers.EnsureRoleAsync(_factory, "Patient");
        return await TestUsers.SignedInClientAsync(_factory, "Receptionist");
    }

    // ---------- Who can open the page ----------

    [Fact]
    public async Task Receptionist_CanOpenForm()
    {
        var client = await ReceptionistAsync();

        var html = await client.GetStringAsync(Page);

        Assert.Contains("<label class=\"form-label\" for=\"FullName\">Full name</label>", html);
        Assert.Contains("<label class=\"form-label\" for=\"IdNumber\">ID number</label>", html);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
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

    [Fact]
    public async Task SelfRegistrationPage_IsSwitchedOff()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/Identity/Account/Register");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- Registering ----------

    [Fact]
    public async Task ValidForm_CreatesPatientAccountAndRecord()
    {
        var email = NewEmail();
        var client = await ReceptionistAsync();

        var response = await PostFormAsync(client, ValidForm(email, "test 1234 5678"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Reception/PatientLink/", response.Headers.Location!.OriginalString);

        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.True(user!.MustChangePassword);
        Assert.True(user.IsActive);
        Assert.False(await users.HasPasswordAsync(user));   // they set it through their link
        Assert.Equal(new[] { "Patient" }, await users.GetRolesAsync(user));

        var patient = await db.Patients.SingleAsync(p => p.ApplicationUserId == user.Id);
        Assert.Equal("TEST12345678", patient.IdNumber);   // spaces removed, upper case
        Assert.Equal(new DateOnly(1990, 1, 15), patient.DateOfBirth);
        Assert.Null(patient.MobileNumber);
    }

    [Fact]
    public async Task DuplicateIdTypeAndNumber_IsRejected_WithErrorNextToField()
    {
        var idNumber = NewIdNumber();
        var client = await ReceptionistAsync();
        await PostFormAsync(client, ValidForm(NewEmail(), idNumber));

        var secondEmail = NewEmail();
        var response = await PostFormAsync(client, ValidForm(secondEmail, idNumber.ToLowerInvariant()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("A patient with this ID type and number is already registered.", html);
        Assert.Contains("data-valmsg-for=\"IdNumber\"", html);
        await AssertNoAccountAsync(secondEmail);
    }

    [Fact]
    public async Task ExistingEmail_IsRejected()
    {
        var email = NewEmail();
        var client = await ReceptionistAsync();
        await PostFormAsync(client, ValidForm(email, NewIdNumber()));

        var response = await PostFormAsync(client, ValidForm(email, NewIdNumber()));

        Assert.Contains("An account with this email already exists.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FutureDateOfBirth_IsRejected()
    {
        var email = NewEmail();
        var form = ValidForm(email, NewIdNumber());
        form["DateOfBirth"] = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd");

        var response = await PostFormAsync(await ReceptionistAsync(), form);

        Assert.Contains("Date of birth must be a real date, not in the future.", await response.Content.ReadAsStringAsync());
        await AssertNoAccountAsync(email);
    }

    // Mobile number rule brought over from main's Register page: optional +, then 7-15 digits or spaces.
    [Theory]
    [InlineData("abc-defg")]
    [InlineData("12345")]
    [InlineData("(071) 234-567")]
    public async Task InvalidMobileNumber_IsRejected(string mobile)
    {
        var email = NewEmail();
        var form = ValidForm(email, NewIdNumber());
        form["MobileNumber"] = mobile;

        var response = await PostFormAsync(await ReceptionistAsync(), form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Razor encodes "+" as &#x2B; in the page.
        Assert.Contains("Enter a valid mobile number, for example 71234567 or &#x2B;267 71234567.", await response.Content.ReadAsStringAsync());
        await AssertNoAccountAsync(email);
    }

    [Theory]
    [InlineData("71234567")]
    [InlineData("+267 71234567")]
    public async Task ValidMobileNumber_IsAccepted(string mobile)
    {
        var form = ValidForm(NewEmail(), NewIdNumber());
        form["MobileNumber"] = mobile;

        var response = await PostFormAsync(await ReceptionistAsync(), form);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task EmptyForm_ShowsAnErrorForEachRequiredField()
    {
        var response = await PostFormAsync(await ReceptionistAsync(), new Dictionary<string, string>());

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Enter the patient&#x27;s full name.", html);
        Assert.Contains("Choose an ID type.", html);
        Assert.Contains("Enter the ID number.", html);
        Assert.Contains("Enter the date of birth.", html);
        Assert.Contains("Enter the patient&#x27;s email address.", html);
    }

    [Fact]
    public async Task OtherRole_CannotPostTheForm()
    {
        var email = NewEmail();
        var clinician = await TestUsers.SignedInClientAsync(_factory, "Clinician");

        var response = await clinician.PostAsync(Page, new FormUrlEncodedContent(ValidForm(email, NewIdNumber())));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        await AssertNoAccountAsync(email);
    }

    [Fact]
    public void NormaliseIdNumber_RemovesSpacesAndUpperCases()
    {
        Assert.Equal("AB123456", PatientRegistrationService.NormaliseIdNumber(" ab 123 456 "));
    }

    // ---------- National ID: exactly 9 digits ----------

    // A synthetic 9-digit number, different every time so tests don't clash.
    private static string NewNationalId() => Random.Shared.Next(100_000_000, 1_000_000_000).ToString();

    [Fact]
    public async Task NationalId_WithNineDigits_IsAccepted_SpacesIgnored()
    {
        var email = NewEmail();
        var digits = NewNationalId();
        var form = ValidForm(email, $"{digits[..3]} {digits[3..6]} {digits[6..]}");
        form["IdType"] = "National ID";

        var response = await PostFormAsync(await ReceptionistAsync(), form);

        Assert.StartsWith("/Reception/PatientLink/", response.Headers.Location!.OriginalString);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.Patients.AnyAsync(p => p.IdType == "National ID" && p.IdNumber == digits));
    }

    [Theory]
    [InlineData("12345678")]      // 8 digits
    [InlineData("1234567890")]    // 10 digits
    [InlineData("12345678A")]     // a letter
    [InlineData("123-456-789")]   // hyphens
    [InlineData("١٢٣٤٥٦٧٨٩")]     // 9 digits, but not 0-9
    public async Task NationalId_NotNineDigits_IsRejected_WithErrorNextToField(string idNumber)
    {
        var email = NewEmail();
        var form = ValidForm(email, idNumber);
        form["IdType"] = "National ID";

        var response = await PostFormAsync(await ReceptionistAsync(), form);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("A National ID number is exactly 9 digits, numbers only.", html);
        Assert.Contains("data-valmsg-for=\"IdNumber\"", html);
        await AssertNoAccountAsync(email);
    }

    [Fact]
    public async Task Passport_IsNotHeldToTheNineDigitRule()
    {
        var response = await PostFormAsync(await ReceptionistAsync(), ValidForm(NewEmail(), "AB12"));

        Assert.StartsWith("/Reception/PatientLink/", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Form_ExplainsTheNineDigitRule()
    {
        var html = await (await ReceptionistAsync()).GetStringAsync(Page);

        Assert.Contains("id=\"IdNumber-hint\"", html);
        Assert.Contains("aria-describedby=\"IdNumber-hint IdNumber-error\"", html);
    }

    private async Task AssertNoAccountAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByEmailAsync(email));
    }
}
