using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// D3: the list behind each manager report tile. The three filters below mirror
// ManagerReportService exactly, so a tile's number equals the rows in its list.
// ManagerReportDetailsTests.EveryTileMatchesItsList fails if they ever drift apart.
// Reasons for visit, follow-up notes and decline reasons are never selected, so they
// cannot reach the page.
public sealed class ManagerReportDetailsService(ApplicationDbContext db, ClinicTime clinicTime)
{
    public const int PageSize = 25;

    // Set to false to hide patient names from these lists (the column then reads "Not shown").
    // Hidden until the Product Owner confirms Managers may see patient names (brief: "limited management information").
    public static readonly bool ShowPatientNames = false;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Ctx(
        string ReportType, int FacilityId, string FacilityName, DateOnly From, DateOnly Through,
        string Range, int Page, DateOnly Today, TimeSpan Offset, DateTime UtcNow);

    // Null when the report type or facility does not exist.
    public async Task<ReportDetailsViewModel?> GetAsync(
        string? reportType, int facilityId, DateOnly from, DateOnly through, int page,
        CancellationToken cancellationToken = default)
    {
        var facilityName = await db.Facilities.AsNoTracking()
            .Where(f => f.Id == facilityId)
            .Select(f => f.Name)
            .FirstOrDefaultAsync(cancellationToken);
        if (facilityName is null)
            return null;

        var utcNow = clinicTime.GetUtcNow();
        var localNow = clinicTime.GetLocalNow();
        var offset = TimeSpan.FromMinutes(Math.Round((localNow - utcNow).TotalMinutes));
        var range = $"{from.ToString("d MMM", Inv)} to {through.ToString("d MMM yyyy", Inv)}";
        var c = new Ctx(reportType ?? string.Empty, facilityId, facilityName, from, through, range, page,
            DateOnly.FromDateTime(localNow), offset, utcNow);

        switch (reportType)
        {
            case ManagerReportTypes.Appointments:
                return await AppointmentListAsync(c, AppointmentsIn(facilityId, from, through),
                    "All appointments",
                    "Every appointment that starts in these dates, whatever its status.",
                    null, cancellationToken);

            case ManagerReportTypes.Attended:
                return await AppointmentListAsync(c,
                    AppointmentsIn(facilityId, from, through).Where(a => a.Status == AppointmentStatuses.Completed),
                    "Attended appointments",
                    "Appointments in these dates that were marked Attended.",
                    null, cancellationToken);

            case ManagerReportTypes.DidNotAttend:
                return await AppointmentListAsync(c,
                    AppointmentsIn(facilityId, from, through).Where(a => a.Status == AppointmentStatuses.Missed),
                    "Appointments not attended",
                    "Appointments in these dates that were marked Did not attend.",
                    null, cancellationToken);

            case ManagerReportTypes.Cancelled:
                return await AppointmentListAsync(c,
                    AppointmentsIn(facilityId, from, through).Where(a => a.Status == AppointmentStatuses.Cancelled),
                    "Cancelled appointments",
                    "Appointments in these dates that were cancelled.",
                    null, cancellationToken);

            case ManagerReportTypes.NoShowRate:
            {
                var outcomes = AppointmentsIn(facilityId, from, through)
                    .Where(a => a.Status == AppointmentStatuses.Completed || a.Status == AppointmentStatuses.Missed);
                var total = await outcomes.CountAsync(cancellationToken);
                var missed = await outcomes.CountAsync(a => a.Status == AppointmentStatuses.Missed, cancellationToken);
                var note = total == 0
                    ? "There are no attended or missed appointments in these dates, so there is no rate."
                    : $"{missed} of {total} recorded outcomes were Did not attend " +
                      $"({ManagerReportPageService.Percent((decimal)missed / total)}). " +
                      "Scheduled and cancelled appointments are not counted.";
                return await AppointmentListAsync(c, outcomes,
                    "Appointments behind the no-show rate",
                    "Appointments in these dates with a recorded outcome, Attended or Did not attend.",
                    note, cancellationToken);
            }

            case ManagerReportTypes.PendingRequests:
            case ManagerReportTypes.OldestWait:
                return await PendingListAsync(c, PendingRequestsIn(facilityId, from, through),
                    reportType == ManagerReportTypes.OldestWait ? "Pending requests, longest wait first" : "Pending requests",
                    "Requests still waiting for review whose wanted date falls in these dates. The longest wait is at the top.",
                    cancellationToken);

            case ManagerReportTypes.OpenFollowUps:
                return await FollowUpListAsync(c, OpenFollowUpsIn(facilityId, from, through),
                    "Open follow-ups",
                    "Follow-ups still waiting to be booked that are due in these dates. The most overdue are first.",
                    cancellationToken);

            case ManagerReportTypes.OverdueFollowUps:
                return await FollowUpListAsync(c,
                    OpenFollowUpsIn(facilityId, from, through).Where(f => f.DueBy < c.Today),
                    "Overdue follow-ups",
                    "Open follow-ups due in these dates that are already past their due-by date.",
                    cancellationToken);

            default:
                return null;
        }
    }

    // ---- The three filters. Keep them identical to ManagerReportService. ----

    private IQueryable<Appointment> AppointmentsIn(int facilityId, DateOnly from, DateOnly through)
    {
        var firstStart = from.ToDateTime(TimeOnly.MinValue);
        var query = db.Appointments.AsNoTracking()
            .Where(a => a.Practitioner.FacilityId == facilityId && a.StartTime >= firstStart);
        if (through < DateOnly.MaxValue)
        {
            var endExclusive = through.AddDays(1).ToDateTime(TimeOnly.MinValue);
            query = query.Where(a => a.StartTime < endExclusive);
        }
        return query;
    }

    private IQueryable<AppointmentRequest> PendingRequestsIn(int facilityId, DateOnly from, DateOnly through) =>
        db.AppointmentRequests.AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.Status == AppointmentRequestStatuses.Pending
                && r.TargetDate >= from && r.TargetDate <= through);

    private IQueryable<FollowUp> OpenFollowUpsIn(int facilityId, DateOnly from, DateOnly through) =>
        db.FollowUps.AsNoTracking()
            .Where(f => f.Appointment.Practitioner.FacilityId == facilityId && f.Status == FollowUpStatuses.Open
                && f.DueBy >= from && f.DueBy <= through);

    // ---- The three kinds of list ----

        // One row per list item. Patient is null while names are hidden: FullName is never selected.
    private sealed record AppointmentRow(DateTime StartTime, string Practitioner, string? Patient, string Status);
    private sealed record PendingRow(string TrackingReference, string? Patient, DateOnly TargetDate, DateTime CreatedAt);
    private sealed record FollowUpRow(string? Patient, string Practitioner, DateOnly DueBy);

    private async Task<ReportDetailsViewModel> AppointmentListAsync(
        Ctx c, IQueryable<Appointment> query, string title, string description, string? note,
        CancellationToken cancellationToken)
    {
        var (total, pageCount, page) = await PagingAsync(query, c.Page, cancellationToken);
        var pageOfRows = query
            .OrderBy(a => a.StartTime).ThenBy(a => a.Id)
            .Skip((page - 1) * PageSize).Take(PageSize);

        // While names are hidden, FullName is not selected at all, so the Patients table is never read.
        var rows = ShowPatientNames
            ? await pageOfRows
                .Select(a => new AppointmentRow(a.StartTime, a.Practitioner.FullName, a.Patient.FullName, a.Status))
                .ToListAsync(cancellationToken)
            : await pageOfRows
                .Select(a => new AppointmentRow(a.StartTime, a.Practitioner.FullName, null, a.Status))
                .ToListAsync(cancellationToken);

        return Build(c, title, description, note, total, page, pageCount,
            new[] { "Date and time", "Practitioner", "Patient", "Status" },
            rows.Select(r => (IReadOnlyList<string>)new[]
            {
                r.StartTime.ToString("ddd d MMM yyyy, HH:mm", Inv),
                r.Practitioner,
                PatientCell(r.Patient),
                AppointmentStatuses.Label(r.Status)
            }).ToList());
    }

    private async Task<ReportDetailsViewModel> PendingListAsync(
        Ctx c, IQueryable<AppointmentRequest> query, string title, string description,
        CancellationToken cancellationToken)
    {
        var (total, pageCount, page) = await PagingAsync(query, c.Page, cancellationToken);
        var pageOfRows = query
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip((page - 1) * PageSize).Take(PageSize);

        var rows = ShowPatientNames
            ? await pageOfRows
                .Select(r => new PendingRow(r.TrackingReference, r.Patient.FullName, r.TargetDate, r.CreatedAt))
                .ToListAsync(cancellationToken)
            : await pageOfRows
                .Select(r => new PendingRow(r.TrackingReference, null, r.TargetDate, r.CreatedAt))
                .ToListAsync(cancellationToken);

        return Build(c, title, description, null, total, page, pageCount,
            new[] { "Reference", "Patient", "Date wanted", "Received", "Waiting" },
            rows.Select(r => (IReadOnlyList<string>)new[]
            {
                r.TrackingReference,
                PatientCell(r.Patient),
                r.TargetDate.ToString("ddd d MMM yyyy", Inv),
                (r.CreatedAt + c.Offset).ToString("d MMM, HH:mm", Inv),
                Waiting(c.UtcNow - r.CreatedAt)
            }).ToList());
    }

    private async Task<ReportDetailsViewModel> FollowUpListAsync(
        Ctx c, IQueryable<FollowUp> query, string title, string description,
        CancellationToken cancellationToken)
    {
        var (total, pageCount, page) = await PagingAsync(query, c.Page, cancellationToken);
        var pageOfRows = query
            .OrderBy(f => f.DueBy).ThenBy(f => f.Id)
            .Skip((page - 1) * PageSize).Take(PageSize);

        var rows = ShowPatientNames
            ? await pageOfRows
                .Select(f => new FollowUpRow(f.Appointment.Patient.FullName, f.Appointment.Practitioner.FullName, f.DueBy))
                .ToListAsync(cancellationToken)
            : await pageOfRows
                .Select(f => new FollowUpRow(null, f.Appointment.Practitioner.FullName, f.DueBy))
                .ToListAsync(cancellationToken);

        return Build(c, title, description, null, total, page, pageCount,
            new[] { "Patient", "Practitioner", "Due by", "Timing", "Status" },
            rows.Select(r => (IReadOnlyList<string>)new[]
            {
                PatientCell(r.Patient),
                r.Practitioner,
                r.DueBy.ToString("ddd d MMM yyyy", Inv),
                DueText(r.DueBy, c.Today),
                "Open"
            }).ToList());
    }

    private static string PatientCell(string? name) =>
        !ShowPatientNames ? "Not shown"
        : string.IsNullOrWhiteSpace(name) ? "Patient details unavailable"
        : name;

    // ---- Helpers ----

    private static async Task<(int Total, int PageCount, int Page)> PagingAsync<T>(
        IQueryable<T> query, int page, CancellationToken cancellationToken)
    {
        var total = await query.CountAsync(cancellationToken);
        var pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        return (total, pageCount, Math.Clamp(page, 1, pageCount));
    }

    private static ReportDetailsViewModel Build(
        Ctx c, string title, string description, string? note, int total, int page, int pageCount,
        IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows) =>
        new()
        {
            ReportType = c.ReportType,
            Title = title,
            Description = description,
            SummaryNote = note,
            FacilityId = c.FacilityId,
            FacilityName = c.FacilityName,
            FromText = c.From.ToString("yyyy-MM-dd", Inv),
            ToText = c.Through.ToString("yyyy-MM-dd", Inv),
            RangeText = c.Range,
            Total = total,
            Page = page,
            PageCount = pageCount,
            Headers = headers,
            Rows = rows
        };

    private static string Waiting(TimeSpan span)
    {
        if (span.TotalHours < 1) return "Under 1 hour";
        if (span.TotalHours < 48)
        {
            var hours = (int)span.TotalHours;
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }
        return $"{(int)span.TotalDays} days";
    }

    private static string DueText(DateOnly due, DateOnly today)
    {
        var days = today.DayNumber - due.DayNumber;
        if (days == 0) return "Due today";
        if (days > 0) return $"Overdue by {days} day{(days == 1 ? "" : "s")}";
        var ahead = -days;
        return $"Due in {ahead} day{(ahead == 1 ? "" : "s")}";
    }
}