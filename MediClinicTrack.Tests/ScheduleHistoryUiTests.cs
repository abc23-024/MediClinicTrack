using System.Net;

namespace MediClinicTrack.Tests;

// A3: past dates are a read-only history. They must not offer the live refresh or its script.
public class ScheduleHistoryUiTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public ScheduleHistoryUiTests(TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task PastDate_ShowsHistory_WithoutLiveRefreshOrLegend()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var response = await client.GetAsync("/Reception/Schedule?date=2020-01-02");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Appointment history", html);
        Assert.Contains("history-note", html);
        Assert.DoesNotContain("refreshes every 5 seconds", html);
        Assert.DoesNotContain("refresh-toggle", html);
        Assert.DoesNotContain("schedule-legend", html);
        Assert.DoesNotContain("schedule.js", html);
    }

    [Fact]
    public async Task Today_StillShowsTheLiveRefreshAndScript()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync("/Reception/Schedule");

        Assert.Contains("refreshes every 5 seconds", html);
        Assert.Contains("refresh-toggle", html);
        Assert.Contains("schedule.js", html);
        Assert.DoesNotContain("history-note", html);
    }

    [Fact]
    public async Task PastDate_OffersNoActionLinks()
    {
        var client = await TestUsers.SignedInClientAsync(_factory, "Receptionist");

        var html = await client.GetStringAsync("/Reception/Schedule?date=2020-01-02");

        Assert.DoesNotContain("Cancel appointment", html);
        Assert.DoesNotContain("Reschedule", html);
    }
}