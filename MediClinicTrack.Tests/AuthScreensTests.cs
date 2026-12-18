using System.Net;
using System.Text;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

// The sign-in screens: shared look, error states, lockout, reset and change password.
public class AuthScreensTests : IClassFixture<TestAppFactory>
{
    private const string NewPassword = "Fresh-Synthetic-Pass-88";
    private readonly TestAppFactory _factory;

    public AuthScreensTests(TestAppFactory factory) => _factory = factory;

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    // ---------- Shared look ----------

    [Theory]
    [InlineData("/Identity/Account/Login")]
    [InlineData("/Identity/Account/ForgotPassword")]
    [InlineData("/Identity/Account/ForgotPasswordConfirmation")]
    [InlineData("/Identity/Account/ResetPassword?code=abc")]
    [InlineData("/Identity/Account/ResetPasswordConfirmation")]
    [InlineData("/Identity/Account/Lockout")]
    [InlineData("/Identity/Account/AccessDenied")]
    [InlineData("/Identity/Account/Logout")]
    public async Task AuthPage_LoadsSignedOut_WithLogoAndNoMenuBar(string page)
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync(page);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var split = page is "/Identity/Account/Login" or "/Identity/Account/ForgotPassword" or "/Identity/Account/ResetPassword?code=abc";
        var bodyClass = split ? "auth-body auth-split" : "auth-body";
        Assert.Contains($"<body class=\"{bodyClass}\">", html);
        Assert.Equal(split, html.Contains("/img/login.jpg"));
        Assert.Contains("alt=\"MediClinicTrack\"", html);
        Assert.DoesNotContain("Main navigation", html);
    }

    // ---------- Login ----------

    [Fact]
    public async Task Login_HasKeyboardShowHidePasswordButton()
    {
        var html = await TestUsers.CreateClient(_factory).GetStringAsync("/Identity/Account/Login");

        Assert.Contains("Sign in to MediClinicTrack", html);
        Assert.Contains("data-toggle-password=\"Input_Password\"", html);
        Assert.Contains("aria-controls=\"Input_Password\" aria-pressed=\"false\" aria-label=\"Show password\"", html);
    }

    [Fact]
    public async Task Login_WrongPassword_ShowsErrorBox()
    {
        var email = await TestUsers.CreateAsync(_factory, "Patient");

        var response = await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, "Wrong-Password-123");

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("id=\"login-error\"", html);
        Assert.Contains("Couldn't sign you in", html);
        Assert.Contains("Email or password is incorrect.", html);
    }

    [Fact]
    public async Task FiveWrongPasswords_LockTheAccount_AndShowLockoutPage()
    {
        var email = await TestUsers.CreateAsync(_factory, "Receptionist");
        var client = TestUsers.CreateClient(_factory);

        HttpResponseMessage last = null!;
        for (var i = 0; i < 5; i++)
            last = await TestUsers.LogInAsync(client, email, "Wrong-Password-123");

        Assert.Equal(HttpStatusCode.Redirect, last.StatusCode);
        Assert.Equal("/Identity/Account/Lockout", last.Headers.Location!.OriginalString);
        Assert.Contains("locked for <strong>15 minutes</strong>", await client.GetStringAsync("/Identity/Account/Lockout"));

        // Even the right password is refused while locked.
        var right = await TestUsers.LogInAsync(client, email, TestUsers.Password);
        Assert.Equal("/Identity/Account/Lockout", right.Headers.Location!.OriginalString);
    }

    // ---------- Forgot / reset password ----------

    [Fact]
    public async Task ForgotPassword_OnlyEmailIsOffered()
    {
        var html = await TestUsers.CreateClient(_factory).GetStringAsync("/Identity/Account/ForgotPassword");

        Assert.DoesNotContain("method-phone", html);
        Assert.DoesNotContain("Coming soon", html);
        Assert.Contains("<label class=\"form-label\" for=\"Input_Email\">Email address</label>", html);
    }

    [Fact]
    public async Task ForgotPassword_UnknownEmail_GetsTheSameAnswer()
    {
        var response = await StaffFlow.PostFormAsync(TestUsers.CreateClient(_factory), "/Identity/Account/ForgotPassword",
            new Dictionary<string, string> { ["Input.Email"] = "nobody@example.test" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Identity/Account/ForgotPasswordConfirmation", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task ForgotPassword_EmptyEmail_ShowsErrorNextToField()
    {
        var response = await StaffFlow.PostFormAsync(TestUsers.CreateClient(_factory), "/Identity/Account/ForgotPassword",
            new Dictionary<string, string> { ["Input.Email"] = "" });

        Assert.Contains("Enter the email address on your account.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ResetPassword_WithValidLink_ChangesPassword()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");
        string code, token;
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            token = await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(email))!);
            code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        }
        var client = TestUsers.CreateClient(_factory);

        var response = await StaffFlow.PostFormAsync(client, $"/Identity/Account/ResetPassword?code={code}", new Dictionary<string, string>
        {
            ["Input.Code"] = token,          // the page's hidden field
            ["Input.Email"] = email,
            ["Input.Password"] = NewPassword,
            ["Input.ConfirmPassword"] = NewPassword
        });

        Assert.Equal("/Identity/Account/ResetPasswordConfirmation", response.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await TestUsers.LogInAsync(TestUsers.CreateClient(_factory), email, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task ResetPassword_BadLink_SaysItHasExpired()
    {
        var email = await TestUsers.CreateAsync(_factory, "Clinician");

        var response = await StaffFlow.PostFormAsync(TestUsers.CreateClient(_factory), "/Identity/Account/ResetPassword?code=bm90LWEtdG9rZW4",
            new Dictionary<string, string>
            {
                ["Input.Code"] = "not-a-token",
                ["Input.Email"] = email,
                ["Input.Password"] = NewPassword,
                ["Input.ConfirmPassword"] = NewPassword
            });

        Assert.Contains("This reset link has expired or has already been used.", await response.Content.ReadAsStringAsync());
    }

    // ---------- Change password (temporary password at first login) ----------

    [Fact]
    public async Task ChangePassword_SignedOutUser_IsSentToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/Identity/Account/Manage/ChangePassword");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Identity/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task TemporaryPassword_MustBeChanged_ThenGoesToDashboard()
    {
        var email = await TestUsers.CreateAsync(_factory, "Manager");
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            user.MustChangePassword = true;
            await users.UpdateAsync(user);
        }
        var client = TestUsers.CreateClient(_factory);
        await TestUsers.LogInAsync(client, email, TestUsers.Password);

        var page = await client.GetStringAsync("/Identity/Account/Manage/ChangePassword");
        Assert.Contains("You're using a temporary password.", page);

        var response = await StaffFlow.PostFormAsync(client, "/Identity/Account/Manage/ChangePassword", new Dictionary<string, string>
        {
            ["Input.OldPassword"] = TestUsers.Password,
            ["Input.NewPassword"] = NewPassword,
            ["Input.ConfirmPassword"] = NewPassword
        });

        Assert.Equal("/Dashboard", response.Headers.Location!.OriginalString);
        Assert.False((await FindAsync(email)).MustChangePassword);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Manager")).StatusCode);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_ShowsErrorNextToField()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Clinician");

        var response = await StaffFlow.PostFormAsync(client, "/Identity/Account/Manage/ChangePassword", new Dictionary<string, string>
        {
            ["Input.OldPassword"] = "Not-My-Password-1",
            ["Input.NewPassword"] = NewPassword,
            ["Input.ConfirmPassword"] = NewPassword
        });

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Your current password is not correct.", html);
        Assert.Contains("data-valmsg-for=\"Input.OldPassword\"", html);
        Assert.DoesNotContain(NewPassword, html);
    }

    // ---------- Access denied / sign out ----------

    [Fact]
    public async Task AccessDenied_OffersTheWayBackToTheirDashboard()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Patient");

        var denied = await client.GetAsync("/Admin");
        var html = await client.GetStringAsync(denied.Headers.Location!);

        Assert.Contains("You don't have access to this page", html);
        Assert.Contains("Go to my dashboard", html);
    }

    [Fact]
    public async Task SigningOut_ShowsSignedOutPage()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Clinician");
        var token = TestUsers.AntiforgeryToken(await client.GetStringAsync("/Clinician"));

        var response = await client.PostAsync("/Identity/Account/Logout?returnUrl=%2FIdentity%2FAccount%2FLogout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal("/Identity/Account/Logout", response.Headers.Location!.OriginalString);
        Assert.Contains("You've signed out", await client.GetStringAsync("/Identity/Account/Logout"));
        Assert.StartsWith("/Identity/Account/Login", (await client.GetAsync("/Clinician")).Headers.Location!.PathAndQuery);
    }
}
