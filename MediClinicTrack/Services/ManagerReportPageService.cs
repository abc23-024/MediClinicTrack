using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Task D2: reads the Manager dashboard's report filters, checks them, and turns
// ManagerReportService's numbers into tiles with words. The numbers themselves come
// unchanged from ManagerReportService (task D1).
public sealed class ManagerReportPageService(ApplicationDbContext db, ClinicTime clinicTime, ManagerReportService reports)
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;

    public async Task<ManagerReportSectionViewModel> GetAsync(
        int? facilityId, string? fromText, string? toText, CancellationToken cancellationToken = default)
    {
        var model = await GetFiltersAsync(facilityId, fromText, toText, cancellationToken);
        if (model.FacilityId is not int id || model.FromError is not null || model.ToError is not null)
            return model;

        var from = DateOnly.ParseExact(model.FromText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(model.ToText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var report = await reports.GetAsync(id, from, to, cancellationToken);
        model.Tiles = Tiles(report);
        model.IsEmpty = report.Appointments == 0 && report.PendingRequests == 0 && report.OpenFollowUps == 0;
        return model;
    }

    public async Task<ManagerReportSectionViewModel> GetFiltersAsync(
        int? facilityId, string? fromText, string? toText, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(clinicTime.GetLocalNow());

        // Active facilities first, then by name. Inactive ones can still be reported on.
        var facilities = await db.Facilities.AsNoTracking()
            .OrderByDescending(f => f.IsActive).ThenBy(f => f.Name).ThenBy(f => f.Id)
            .Select(f => new { f.Id, f.Name, f.IsActive })
            .ToListAsync(cancellationToken);

        var notices = new List<string>();

        var chosen = facilityId is int id ? facilities.FirstOrDefault(f => f.Id == id) : null;
        if (facilityId is not null && chosen is null)
            notices.Add("That facility was not found, so the first active facility is shown.");
        chosen ??= facilities.FirstOrDefault();

        // Unreadable dates: both go back to the default range, with a plain notice.
        var from = ConfirmationService.ParseDate(fromText);
        var to = ConfirmationService.ParseDate(toText);
        var fromGiven = !string.IsNullOrWhiteSpace(fromText);
        var toGiven = !string.IsNullOrWhiteSpace(toText);
        if ((fromGiven && from is null) || (toGiven && to is null))
        {
            notices.Add($"A date was not understood, so the last {DefaultDays} days are shown.");
            from = null;
            to = null;
        }
        to ??= today;
        // Both ends count, so the default is exactly DefaultDays clinic dates (today and the 29 before it).
        from ??= to.Value.AddDays(-(DefaultDays - 1));

        var (fromError, toError) = CheckRange(from.Value, to.Value);

        var model = new ManagerReportSectionViewModel
        {
            Facilities = facilities
                .Select(f => new SelectListItem(
                    f.IsActive ? f.Name : $"{f.Name} (inactive)",
                    f.Id.ToString(CultureInfo.InvariantCulture),
                    f.Id == chosen?.Id))
                .ToList(),
            FacilityId = chosen?.Id,
            FromText = from.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ToText = to.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Notice = notices.Count == 0 ? null : string.Join(" ", notices),
            FromError = fromError,
            ToError = toError,
            Heading = chosen is not null && fromError is null && toError is null
                ? $"{chosen.Name}, {RangeInWords(from.Value, to.Value)}" : null
        };

        return model;
    }

    // The one rule for a report date range, used by the dashboard and by the lists behind its tiles.
    // At most one message is set. Both null means the range is fine.
    public static (string? FromError, string? ToError) CheckRange(DateOnly from, DateOnly to)
    {
        if (from > to)
            return ("The From date must be on or before the To date.", null);
        if (to.DayNumber - from.DayNumber + 1 > MaxDays)
            return (null, $"Choose a range of {MaxDays} days or fewer.");
        return (null, null);
    }

    private static List<ReportTile> Tiles(ManagerReport r) =>
    [
        new("Appointments", Count(r.Appointments), "All statuses, by appointment date", "report-appointments"),
        new("Attended", Count(r.Attended), "Marked attended", "report-attended"),
        new("Did not attend", Count(r.DidNotAttend), "Marked did not attend", "report-did-not-attend"),
        new("Cancelled", Count(r.Cancelled), "Cancelled appointments", "report-cancelled"),
        new("No-show rate",
            r.NoShowRate is decimal rate ? Percent(rate) : "No attendance recorded",
            "Did not attend ÷ (attended + did not attend)", "report-no-show-rate"),
        new("Pending requests", Count(r.PendingRequests), "By the date the patient wants", "report-pending"),
        new("Oldest wait",
            r.OldestWait is TimeSpan wait ? WaitInWords(wait) : "No pending requests",
            "Since the oldest pending request was sent", "report-oldest-wait"),
        new("Open follow-ups", Count(r.OpenFollowUps), "By due date", "report-open-followups"),
        new("Overdue follow-ups", Count(r.OverdueFollowUps), "Open and past their due date", "report-overdue-followups")
    ];

    private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

    // 0.25 -> "25%", 1/3 -> "33.3%".
    public static string Percent(decimal rate) =>
        Math.Round(rate * 100, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    // "2 days 3 hours", "1 hour 5 minutes", "12 minutes", "Less than a minute".
    public static string WaitInWords(TimeSpan wait)
    {
        if (wait < TimeSpan.FromMinutes(1)) return "Less than a minute";
        if (wait.Days > 0) return Join(Unit(wait.Days, "day"), Unit(wait.Hours, "hour"));
        if (wait.Hours > 0) return Join(Unit(wait.Hours, "hour"), Unit(wait.Minutes, "minute"));
        return Unit(wait.Minutes, "minute");
    }

    private static string Unit(int n, string word) => n switch
    {
        0 => string.Empty,
        1 => $"1 {word}",
        _ => $"{n} {word}s"
    };

    private static string Join(string a, string b) => b.Length == 0 ? a : $"{a} {b}";

    // "15 Nov to 15 Dec 2026", "20 Dec 2025 to 5 Jan 2026", or one day: "15 Dec 2026".
    public static string RangeInWords(DateOnly from, DateOnly to)
    {
        var c = CultureInfo.InvariantCulture;
        if (from == to) return to.ToString("d MMM yyyy", c);
        var first = from.Year == to.Year ? from.ToString("d MMM", c) : from.ToString("d MMM yyyy", c);
        return $"{first} to {to.ToString("d MMM yyyy", c)}";
    }
}