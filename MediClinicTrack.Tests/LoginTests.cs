using System.Net;

namespace MediClinicTrack.Tests;

// Login page: one page for all five roles, no self-registration, generic error message.
public class LoginTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public LoginTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task LoginPage_HasVisibleLabels_AndNoRegisterLink()
    {
        var html = await TestUsers.CreateClient(_factory).GetStringAsync("/Identity/Account/Login");

        Assert.Contains("<label class=\"form-label\" for=\"Input_Email\">Email</label>", html);
        Assert.Contains("<label class=\"form-label\" for=\"Input_Password\">Password</label>", html);
        Assert.DoesNotContain("/Identity/Account/Register", html);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Receptionist")]
    [InlineData("Clinician")]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public async Task EveryRole_CanLogIn(string role)
    {
        var email = await TestUsers.CreateAsync(_factory, role);
        var client = TestUsers.CreateClient(_factory);

        var response = await TestUsers.LogInAsync(client, email, TestUsers.Password);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Dashboard", response.Headers.Location!.OriginalString);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".AspNetCore.Identity.Application="));
    }

    [Fact]
    public async Task WrongPassword_ShowsGenericError()
    {
        var email = await TestUsers.CreateAsync(_factory, "Patient");

        var response = await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, "Not-The-Right-Pass-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Email or password is incorrect.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownEmail_ShowsSameGenericError()
    {
        var response = await TestUsers.LogInAsync(
            TestUsers.CreateClient(_factory), "nobody@example.test", TestUsers.Password);

        Assert.Contains("Email or password is incorrect.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeactivatedAccount_CannotLogIn()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist", isActive: false);

        var response = await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, TestUsers.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Email or password is incorrect.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EmptyForm_ShowsErrorsNextToFields()
    {
        var html = (await (await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), "", ""))
            .Content.ReadAsStringAsync());

        Assert.Contains("The Email field is required.", html);
        Assert.Contains("The Password field is required.", html);
    }
}
