using System.Net;

namespace MediClinicTrack.Tests;

// VS Code port forwarding (Dev Tunnels): set-password links must use the tunnel address,
// but only when the forwarded address is trustworthy.
public class TunnelLinkTests
{
    private const string TunnelHost = "abc123-7248.uks1.devtunnels.ms";

    // Creates a staff account while every request carries the given X-Forwarded-Host,
    // and returns the set-password link the Admin sees.
    private static async Task<string> LinkSeenByAdminAsync(IPAddress callerIp, string forwardedHost)
    {
        using var factory = new TestAppFactory { RemoteIp = callerIp };
        foreach (var role in new[] { "Receptionist", "Clinician", "Manager" })
            await TestUsers.EnsureRoleAsync(factory, role);

        var admin = await TestUsers.SignedInClientAsync(factory, "Admin");
        admin.DefaultRequestHeaders.Add("X-Forwarded-Host", forwardedHost);
        admin.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Tunnel");
        return link;
    }

    // Creates a staff account and returns the HTML of the page that shows the new link.
    private static async Task<string> SetupPageSeenByAdminAsync(string? forwardedHost)
    {
        using var factory = new TestAppFactory { RemoteIp = IPAddress.Loopback };
        await TestUsers.EnsureRoleAsync(factory, "Clinician");

        var admin = await TestUsers.SignedInClientAsync(factory, "Admin");
        if (forwardedHost is not null)
        {
            admin.DefaultRequestHeaders.Add("X-Forwarded-Host", forwardedHost);
            admin.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        }

        var created = await StaffFlow.PostFormAsync(admin, "/Admin/CreateStaff", new Dictionary<string, string>
        {
            ["FirstName"] = "Kagiso",
            ["Surname"] = "Warning",
            ["Role"] = "Clinician"
        });
        return await admin.GetStringAsync(created.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task OnLocalhost_AdminIsWarnedLinkWorksOnThisComputerOnly()
    {
        var html = await SetupPageSeenByAdminAsync(forwardedHost: null);

        Assert.Contains("id=\"local-link-warning\"", html);
        Assert.Contains("This link only works on this computer.", html);
    }

    [Fact]
    public async Task ThroughTunnel_NoLocalhostWarning()
    {
        var html = await SetupPageSeenByAdminAsync(TunnelHost);

        Assert.Contains($"https://{TunnelHost}/Identity/Account/SetPassword", html);
        Assert.DoesNotContain("id=\"local-link-warning\"", html);
    }

    [Theory]
    [InlineData("https://localhost:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://127.0.0.1:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://[::1]:7248/Identity/Account/SetPassword?userId=1", true)]
    [InlineData("https://abc123-7248.uks1.devtunnels.ms/Identity/Account/SetPassword?userId=1", false)]
    [InlineData(null, false)]
    public void LinkWorksOnThisComputerOnly_SpotsLocalAddresses(string? link, bool expected)
    {
        var model = new MediClinicTrack.Models.SetupLinkViewModel { Link = link };

        Assert.Equal(expected, model.LinkWorksOnThisComputerOnly);
    }

    [Fact]
    public async Task ThroughLocalTunnel_LinkUsesTunnelAddress()
    {
        var link = await LinkSeenByAdminAsync(IPAddress.Loopback, TunnelHost);

        Assert.StartsWith($"https://{TunnelHost}/Identity/Account/SetPassword?userId=", link);
    }

    [Fact]
    public async Task FakedHostThatIsNotATunnel_IsIgnored()
    {
        var link = await LinkSeenByAdminAsync(IPAddress.Loopback, "evil.example.com");

        Assert.StartsWith("https://localhost/Identity/Account/SetPassword?userId=", link);
    }

    [Fact]
    public async Task TunnelHeaderFromAnotherComputer_IsIgnored()
    {
        // Only the tunnel program on this machine may forward headers.
        var link = await LinkSeenByAdminAsync(IPAddress.Parse("203.0.113.9"), TunnelHost);

        Assert.StartsWith("https://localhost/Identity/Account/SetPassword?userId=", link);
    }

    [Fact]
    public async Task WithoutTunnel_LinkStaysLocal()
    {
        using var factory = new TestAppFactory();
        foreach (var role in new[] { "Clinician" })
            await TestUsers.EnsureRoleAsync(factory, role);
        var admin = await TestUsers.SignedInClientAsync(factory, "Admin");

        var (_, link, _) = await StaffFlow.CreateWithLinkAsync(admin, "Clinician", "Local");

        Assert.StartsWith("https://localhost/Identity/Account/SetPassword?userId=", link);
    }
}
