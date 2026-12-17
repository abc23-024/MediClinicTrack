using System.Net;

namespace MediClinicTrack.Tests;

// Dark mode switch. The switching itself runs in the browser (site.js); these tests check
// that every layout sends the switch and the early theme script, and that the files exist.
public class DarkModeTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public DarkModeTests(TestAppFactory factory) => _factory = factory;

    private static void AssertHasSwitch(string html)
    {
        // A real button acting as a switch: no visible text, but a name ("Dark mode") and an
        // on/off state for screen readers, and a tooltip on hover.
        Assert.Matches("<button type=\"button\" class=\"theme-switch\" role=\"switch\" aria-checked=\"false\"\\s+" +
                       "aria-label=\"Dark mode\" title=\"Dark mode\" data-theme-toggle>", html);
        Assert.Contains("class=\"theme-switch-sun\"", html);
        Assert.Contains("class=\"theme-switch-moon\"", html);
        Assert.DoesNotContain("<span>Dark mode</span>", html);   // no visible text any more
        AssertThemeAppliedBeforeStyles(html);
    }

    // The saved theme is applied in <head> on EVERY page, with or without the switch.
    private static void AssertThemeAppliedBeforeStyles(string html)
    {
        // The saved theme is applied in <head>, before the stylesheets, so the page never flashes white.
        // (Stylesheet file names get a version stamp, e.g. site.cn5j0yo39w.css, so look for the first <link>.)
        var script = html.IndexOf("localStorage.getItem(\"mct-theme\")", StringComparison.Ordinal);
        var firstLink = html.IndexOf("<link", StringComparison.Ordinal);
        Assert.True(script > 0 && script < firstLink, "Theme script must come before the stylesheets.");
    }

    // UI revamp (Phenyo's request): the switch shows only when signed in. Sign-in pages
    // still follow the saved choice or the device setting, so dark mode keeps working there.
    [Fact]
    public async Task SignInPages_HaveNoSwitch_ButKeepTheSavedTheme()
    {
        var html = await TestUsers.CreateClient(_factory).GetStringAsync("/Identity/Account/Login");

        Assert.DoesNotContain("data-theme-toggle", html);
        AssertThemeAppliedBeforeStyles(html);
    }

    [Theory]
    [InlineData("Admin", "/Admin")]
    [InlineData("Receptionist", "/Reception")]
    [InlineData("Clinician", "/Clinician")]
    [InlineData("Manager", "/Manager")]
    public async Task StaffWorkspace_HasTheSwitch_AndNoHighContrast(string role, string page)
    {
        var client = await TestUsers.SignedInClientAsync(_factory, role);

        var html = await client.GetStringAsync(page);

        AssertHasSwitch(html);
        Assert.DoesNotContain("data-contrast-toggle", html);
        Assert.DoesNotContain("High contrast", html);
    }

    [Fact]
    public async Task PublicPages_HaveTheSwitch_OnlyWhenSignedIn()
    {
        var signedOut = await TestUsers.CreateClient(_factory).GetStringAsync("/Home/Privacy");
        Assert.DoesNotContain("data-theme-toggle", signedOut);
        AssertThemeAppliedBeforeStyles(signedOut);

        var signedIn = await (await TestUsers.SignedInClientAsync(_factory, "Admin")).GetStringAsync("/Home/Privacy");
        AssertHasSwitch(signedIn);
    }

    [Fact]
    public async Task ScriptAndStyles_AreServed()
    {
        var client = TestUsers.CreateClient(_factory);

        var js = await client.GetStringAsync("/js/site.js");
        var css = await client.GetStringAsync("/css/site.css");

        Assert.Contains("[data-theme-toggle]", js);
        Assert.Contains("html[data-bs-theme=\"dark\"]", css);
    }

    [Fact]
    public async Task NoFixedDarkText_ThatWouldDisappearInDarkMode()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Admin");

        foreach (var page in new[] { "/Admin", "/Home/Privacy" })
        {
            var response = await client.GetAsync(page);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("text-dark", await response.Content.ReadAsStringAsync());
        }
    }
}
