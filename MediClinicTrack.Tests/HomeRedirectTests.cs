using System.Net;

namespace MediClinicTrack.Tests;

// GET / : no public landing page. Signed out -> login screen; signed in -> own dashboard.
public class HomeRedirectTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public HomeRedirectTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task SignedOut_HomeGoesToLogin()
    {
        var response = await TestUsers.CreateClient(_factory).GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Identity/Account/Login", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task SignedOut_FollowingTheRedirect_ShowsLoginScreen()
    {
        // This client follows redirects, like a browser.
        var html = await _factory.CreateHttpsClient().GetStringAsync("/");

        Assert.Contains("Sign in to MediClinicTrack", html);
    }

    [Theory]
    [InlineData("Admin", "/Admin")]
    [InlineData("Receptionist", "/Reception")]
    [InlineData("Clinician", "/Clinician")]
    [InlineData("Manager", "/Manager")]
    public async Task SignedInStaff_HomeGoesToTheirDashboard(string role, string dashboard)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var home = await client.GetAsync("/");
        Assert.Equal("/Dashboard", home.Headers.Location!.OriginalString);

        var dashboardRedirect = await client.GetAsync("/Dashboard");
        Assert.Equal(dashboard, dashboardRedirect.Headers.Location!.OriginalString);
    }

    // Changed for US05 5.4: patients now have a real dashboard at /Patient instead of the
    // holding page. (The holding page is kept for accounts with no role; see PatientDashboardTests.)
    [Fact]
    public async Task Patient_IsForwardedToPatientDashboard_WithoutLooping()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Patient");

        var response = await client.GetAsync("/Dashboard");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Patient", response.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Patient")).StatusCode);
    }
}
