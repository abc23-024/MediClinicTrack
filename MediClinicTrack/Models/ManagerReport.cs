namespace MediClinicTrack.Models;

public sealed record ManagerReport(
    int Appointments,
    int Attended,
    int DidNotAttend,
    int Cancelled,
    int PendingRequests,
    TimeSpan? OldestWait,
    int OpenFollowUps,
    int OverdueFollowUps)
{
    // Scheduled and cancelled appointments have no attendance outcome.
    public decimal? NoShowRate => Attended + DidNotAttend == 0
        ? null
        : (decimal)DidNotAttend / (Attended + DidNotAttend);
}
