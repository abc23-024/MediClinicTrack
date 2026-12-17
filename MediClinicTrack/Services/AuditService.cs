
using System.Security.Claims;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Writes and reads the audit log (AuditEntries table).
// StaffAccountService calls RecordAsync inside the same database transaction as the change,
// so a change is never saved without its audit row (and the other way round).
public class AuditService
{
    private readonly ApplicationDbContext _db;

    public AuditService(ApplicationDbContext db) => _db = db;

    public async Task RecordAsync(string actorUserId, AuditAction action, string? targetUserId, string summary)
    {
        _db.AuditEntries.Add(new AuditEntry
        {
            OccurredAt = DateTime.UtcNow,
            ActorUserId = actorUserId,
            Action = action,
            TargetUserId = targetUserId,
            Summary = summary.Length > 500 ? summary[..500] : summary
        });
        await _db.SaveChangesAsync();
    }

    // Newest first, with names and emails ready to show.
    public async Task<IReadOnlyList<AuditRow>> RecentAsync(int count)
    {
        var entries = await _db.AuditEntries
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
            .Take(count)
            .Select(a => new { a.Id, a.OccurredAt, a.Action, a.Summary, a.ActorUserId, a.TargetUserId })
            .ToListAsync();

        var userIds = entries.Select(e => e.ActorUserId)
            .Concat(entries.Where(e => e.TargetUserId != null).Select(e => e.TargetUserId!))
            .Distinct().ToList();
        var emails = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Email ?? "");
        var nameClaimTypes = new[] { ClaimTypes.GivenName, ClaimTypes.Surname, StaffNames.TitleClaim };
        var names = (await _db.UserClaims
                .Where(c => userIds.Contains(c.UserId) && nameClaimTypes.Contains(c.ClaimType))
                .Select(c => new { c.UserId, c.ClaimType, c.ClaimValue })
                .ToListAsync())
            .ToLookup(c => c.UserId, c => new Claim(c.ClaimType!, c.ClaimValue ?? ""));

        string Name(string id) => StaffAccountService.DisplayName(names[id], emails.GetValueOrDefault(id, "(unknown account)"));

        return entries.Select(e => new AuditRow(
            e.Id,
            DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc),
            Label(e.Action),
            Name(e.ActorUserId),
            e.TargetUserId is null ? "" : emails.GetValueOrDefault(e.TargetUserId, "(unknown account)"),
            e.Summary)).ToList();
    }

    public static string Label(AuditAction action) => action switch
    {
        AuditAction.AccountCreated => "Account created",
        AuditAction.DetailsEdited => "Details edited",
        AuditAction.RoleChanged => "Role changed",
        AuditAction.Deactivated => "Deactivated",
        AuditAction.Reactivated => "Reactivated",
        AuditAction.SetPasswordLinkMade => "Password link made",
        AuditAction.ScheduleViewed => "Schedule viewed",
        AuditAction.TriageViewed => "Triage viewed",
        AuditAction.AppointmentConfirmed => "Appointment confirmed",
        AuditAction.ClinicianLinked => "Clinician account linked",
        AuditAction.ClinicianUnlinked => "Clinician account unlinked",
        AuditAction.ClinicianDayViewed => "Clinician day viewed",
        AuditAction.AppointmentOutcomeRecorded => "Appointment outcome recorded",
        AuditAction.RequestDeclined => "Request declined",
        AuditAction.RequestCancelled => "Request cancelled",
        AuditAction.FollowUpRequested => "Follow-up requested",
        AuditAction.FollowUpsViewed => "Follow-ups viewed",
        AuditAction.AppointmentCancelled => "Appointment cancelled",
        AuditAction.FollowUpBooked => "Follow-up booked",
        AuditAction.ConfirmViewed => "Confirm page viewed",
        AuditAction.ManagerReportViewed => "Manager report viewed",
        AuditAction.AppointmentRescheduled => "Appointment rescheduled",
        AuditAction.RescheduleViewed => "Reschedule page viewed",
        AuditAction.PatientSearched => "Patients searched",
        AuditAction.RequestCreatedForPatient => "Request created for patient",
        AuditAction.BookForPatientViewed => "Book-for-patient form viewed",
        AuditAction.ManagerReportExported => "Manager report exported",
        _ => action.ToString()
    };
}
