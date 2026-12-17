using MediClinicTrack.Models;
using MediClinicTrack.Services;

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

    [Theory]
    [InlineData(false, "Cancelled")]
    [InlineData(true, "Rescheduled")]
    public void HistoricalCancellation_DistinguishesRescheduledOriginal(
        bool isRescheduled,
        string expectedLabel)
    {
        var appointment = new HistoricalAppointmentViewModel
        {
            Status = AppointmentStatuses.Cancelled,
            IsRescheduled = isRescheduled
        };

        Assert.Equal(expectedLabel, appointment.DisplayStatus);

        // The underlying status must remain unchanged.
        Assert.Equal(
            AppointmentStatuses.Cancelled,
            appointment.Status);

        Assert.True(appointment.IsReadOnly);
        Assert.False(appointment.CanCancel);
        Assert.False(appointment.CanReschedule);
    }

    [Theory]
    [InlineData(true, "Awaiting outcome")]
    [InlineData(false, "Scheduled")]
    public void ScheduleCell_DisplaysScheduledStatusBasedOnStart(
        bool hasStarted,
        string expectedLabel)
    {
        var cell = new ScheduleCell
        {
            State = CellState.Booked,
            AppointmentStatus = AppointmentStatuses.Scheduled,
            HasStarted = hasStarted
        };

        Assert.Equal(expectedLabel, cell.DisplayStatus);

        Assert.Equal(
            AppointmentStatuses.Scheduled,
            cell.AppointmentStatus);
    }

    [Theory]
    [InlineData(AppointmentStatuses.Completed, "Attended")]
    [InlineData(AppointmentStatuses.Missed, "Did not attend")]
    [InlineData(AppointmentStatuses.Cancelled, "Cancelled")]
    public void ScheduleCell_PreservesFinalOutcomeLabels(
        string status,
        string expectedLabel)
    {
        var cell = new ScheduleCell
        {
            State = CellState.Booked,
            AppointmentStatus = status,
            HasStarted = true
        };

        Assert.Equal(expectedLabel, cell.DisplayStatus);
        Assert.Equal(status, cell.AppointmentStatus);
    }

    [Theory]
    [InlineData(42, "2026-12-16 09:00", 99, "2026-12-16 14:00", true, 42)]
    [InlineData(7, "2026-12-16 09:00", 42, "2026-12-17 10:00", true, 7)]
    public void TryParseRescheduledOriginalId_ReadsOnlyOriginalAppointmentId(
        int oldId, string oldStart, int newId, string newStart, bool expectedOk, int expectedId)
    {
        var summary = ReschedulingService.AuditSummary(
            oldId,
            DateTime.ParseExact(oldStart, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            newId,
            DateTime.ParseExact(newStart, "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

        var ok = ScheduleService.TryParseRescheduledOriginalId(summary, out var parsedId);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedId, parsedId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Appointment #42 cancelled.")]
    [InlineData("Appointment abc on 2026-12-16 09:00 moved to appointment 99 on 2026-12-16 14:00")]
    [InlineData("Moved appointment 42 on 2026-12-16 09:00")]
    public void TryParseRescheduledOriginalId_RejectsNonRescheduleSummaries(string? summary)
    {
        var ok = ScheduleService.TryParseRescheduledOriginalId(summary, out var parsedId);

        Assert.False(ok);
        Assert.Equal(0, parsedId);
    }
}
