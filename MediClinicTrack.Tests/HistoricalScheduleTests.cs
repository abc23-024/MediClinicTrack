using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class HistoricalScheduleTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public HistoricalScheduleTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    
    [Fact]
    public async Task HistoricalBoard_UsesHistoricalMode()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var yesterday = service.Today().AddDays(-1);

        var board = await service.GetBoardAsync(yesterday);

        var expectedRecords =
            await service.GetHistoricalAppointmentsAsync(yesterday);

        Assert.True(board.IsHistorical);
        Assert.Equal(yesterday, board.Date);

        Assert.Equal(
            expectedRecords.Select(a => a.AppointmentId).ToArray(),
            board.HistoricalAppointments
                .Select(a => a.AppointmentId).ToArray());

        Assert.Equal(
            expectedRecords.Count,
            board.HistoricalAppointmentCount);
    }


    [Fact]
    public async Task TodayBoard_RetainsExistingScheduleMode()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var board = await service.GetBoardAsync(service.Today());

        Assert.False(board.IsHistorical);
        Assert.Empty(board.HistoricalAppointments);
    }

    [Fact]
    public async Task FutureBoard_RetainsExistingScheduleMode()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var tomorrow = service.Today().AddDays(1);

        var board = await service.GetBoardAsync(tomorrow);

        Assert.False(board.IsHistorical);
        Assert.Empty(board.HistoricalAppointments);
    }

    [Fact]
    public async Task UnknownFacility_ReturnsNoHistoricalRecords()
    {
        using var scope = _factory.Services.CreateScope();

        var service = scope.ServiceProvider
            .GetRequiredService<ScheduleService>();

        var records = await service.GetHistoricalAppointmentsAsync(
            service.Today().AddDays(-1),
            int.MaxValue);

        Assert.Empty(records);
    }
}
