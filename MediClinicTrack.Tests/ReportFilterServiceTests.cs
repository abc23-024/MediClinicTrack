using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

// B4: the filters shared by manager report pages. All names are synthetic.
public class ReportFilterServiceTests
{
    // 22:30 UTC on 13 Dec is 00:30 on 14 Dec in Botswana, so "today" is 14 Dec 2026.
    private static readonly DateTime Now = new(2026, 12, 13, 22, 30, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private const string FormAction = "/Manager/Reports/Test";

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private static async Task<ReportFilterService> CreateAsync(bool withData = true)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        if (withData)
        {
            db.Facilities.AddRange(
                new Facility { Id = 1, Name = "Alpha Clinic", IsActive = true },
                new Facility { Id = 2, Name = "Beta Clinic", IsActive = true },
                new Facility { Id = 3, Name = "Closed Clinic", IsActive = false });
            db.Practitioners.AddRange(
                new Practitioner { Id = 1, FullName = "Dr Alpha", FacilityId = 1, IsActive = true },
                new Practitioner { Id = 2, FullName = "Dr Beta", FacilityId = 2, IsActive = true },
                new Practitioner { Id = 3, FullName = "Dr Retired", FacilityId = 1, IsActive = false });
            await db.SaveChangesAsync();
        }
        return new ReportFilterService(db, new ClinicTime(new FixedTimeProvider()));
    }

    [Fact]
    public async Task NoParameters_ShowsTheFirstActiveFacility_AndTheLast30Days()
    {
        var model = await (await CreateAsync()).BuildAsync(null, null, null, null, FormAction, true);

        Assert.Equal(1, model.FacilityId);
        Assert.Equal(Today, model.To);
        Assert.Equal(Today.AddDays(-29), model.From);
        Assert.Null(model.Notice);
        Assert.True(model.CanReport);
    }

    [Fact]
    public async Task UnreadableDate_GoesBackToTheDefaultRange_WithANotice()
    {
        var model = await (await CreateAsync()).BuildAsync(1, "not-a-date", "2026-12-01", null, FormAction, true);

        Assert.Contains("not understood", model.Notice);
        Assert.Equal(Today, model.To);
        Assert.Equal(Today.AddDays(-29), model.From);
        Assert.True(model.CanReport);
    }

    [Theory]
    [InlineData("2025-12-14", false)]   // 366 days, both ends counted: accepted
    [InlineData("2025-12-13", true)]    // 367 days: refused
    public async Task LongRange_Refused_OnlyAbove366Days(string from, bool refused)
    {
        var model = await (await CreateAsync()).BuildAsync(1, from, "2026-12-14", null, FormAction, true);

        Assert.Equal(refused, model.ToError is not null);
        Assert.Equal(!refused, model.CanReport);
    }

    [Fact]
    public async Task ReversedRange_IsRefused()
    {
        var model = await (await CreateAsync()).BuildAsync(1, "2026-12-14", "2026-12-01", null, FormAction, true);

        Assert.NotNull(model.FromError);
        Assert.False(model.CanReport);
    }

    [Fact]
    public async Task PractitionerFromAnotherFacility_IsDropped_WithANotice()
    {
        var model = await (await CreateAsync()).BuildAsync(1, null, null, 2, FormAction, true);

        Assert.Null(model.PractitionerId);
        Assert.Contains("does not work at this facility", model.Notice);
    }

    [Fact]
    public async Task PractitionerAtTheFacility_IsKept_AndInactiveOnesAreMarked()
    {
        var model = await (await CreateAsync()).BuildAsync(1, null, null, 1, FormAction, true);

        Assert.Equal(1, model.PractitionerId);
        Assert.Equal("All practitioners", model.Practitioners[0].Text);
        Assert.Contains(model.Practitioners, p => p.Text == "Dr Retired (inactive)");
        Assert.DoesNotContain(model.Practitioners, p => p.Text.Contains("Dr Beta"));
    }

    [Fact]
    public async Task UnknownFacility_FallsBackToTheFirst_WithANotice()
    {
        var model = await (await CreateAsync()).BuildAsync(999, null, null, null, FormAction, true);

        Assert.Equal(1, model.FacilityId);
        Assert.Contains("not found", model.Notice);
    }

    [Fact]
    public async Task InactiveFacility_IsMarkedInTheList()
    {
        var model = await (await CreateAsync()).BuildAsync(null, null, null, null, FormAction, true);

        Assert.Contains(model.Facilities, f => f.Text == "Closed Clinic (inactive)");
    }

    [Fact]
    public async Task PractitionerFilterOff_IgnoresAPractitionerId()
    {
        var model = await (await CreateAsync()).BuildAsync(1, null, null, 1, FormAction, false);

        Assert.Null(model.PractitionerId);
        Assert.Empty(model.Practitioners);
    }

    [Fact]
    public async Task NoFacilities_CannotReport()
    {
        var model = await (await CreateAsync(withData: false)).BuildAsync(null, null, null, null, FormAction, true);

        Assert.Null(model.FacilityId);
        Assert.False(model.CanReport);
    }
}