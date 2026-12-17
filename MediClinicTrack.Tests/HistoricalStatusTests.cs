using MediClinicTrack.Models;

namespace MediClinicTrack.Tests;

public class HistoricalStatusTests
{
    [Theory]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    [InlineData(AppointmentStatuses.Cancelled, "Cancelled")]
    [InlineData(AppointmentStatuses.Scheduled, "Awaiting outcome")]
    public void HistoricalAppointment_DisplaysCorrectStatus(
        string storedStatus,
        string expectedLabel)
    {
        var appointment = new HistoricalAppointmentViewModel
        {
            Status = storedStatus
        };

        Assert.Equal(expectedLabel, appointment.DisplayStatus);
    }

    [Theory]
    [InlineData(AppointmentStatuses.Completed)]
    [InlineData(AppointmentStatuses.Missed)]
    [InlineData(AppointmentStatuses.Cancelled)]
    [InlineData(AppointmentStatuses.Scheduled)]
    public void HistoricalAppointment_IsReadOnly(string status)
    {
        var appointment = new HistoricalAppointmentViewModel
        {
            Status = status
        };

        Assert.True(appointment.IsReadOnly);
        Assert.False(appointment.CanCancel);
        Assert.False(appointment.CanReschedule);
    }

    [Fact]
    public void AwaitingOutcome_DoesNotChangeStoredStatus()
    {
        var appointment = new HistoricalAppointmentViewModel
        {
            Status = AppointmentStatuses.Scheduled
        };

        Assert.Equal("Awaiting outcome", appointment.DisplayStatus);

        Assert.Equal(
            AppointmentStatuses.Scheduled,
            appointment.Status);
    }

    [Fact]
    public void HistoricalBoard_DoesNotTreatTodayAsHistorical()
    {
        var today = new DateOnly(2026, 12, 17);

        var board = new ScheduleBoardViewModel
        {
            Date = today,
            Today = today
        };

        Assert.False(board.IsHistorical);
    }

    [Fact]
    public void HistoricalBoard_RecognisesPreviousDates()
    {
        var today = new DateOnly(2026, 12, 17);

        var board = new ScheduleBoardViewModel
        {
            Date = today.AddDays(-1),
            Today = today
        };

        Assert.True(board.IsHistorical);
    }

    [Fact]
    public void HistoricalBoard_DoesNotTreatFutureDatesAsHistorical()
    {
        var today = new DateOnly(2026, 12, 17);

        var board = new ScheduleBoardViewModel
        {
            Date = today.AddDays(1),
            Today = today
        };

        Assert.False(board.IsHistorical);
    }
}
