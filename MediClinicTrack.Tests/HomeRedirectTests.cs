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

    [Fact]
    public async Task Patient_LandsOnHoldingPage_WithoutLooping()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Patient");

        var response = await client.GetAsync("/Dashboard");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("patient dashboard isn't ready yet", await response.Content.ReadAsStringAsync());
    }
}
