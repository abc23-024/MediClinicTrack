using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Task B3: Appointment outcomes report. Reuses the D2 date validation rules and
// ManagerReportPageService.Percent so the tile and the report never disagree.
public sealed class AppointmentOutcomesReportService(
    ApplicationDbContext db,
    ClinicTime clinicTime)
{
    public const int DefaultDays = ManagerReportPageService.DefaultDays;
    public const int MaxDays = ManagerReportPageService.MaxDays;

    public async Task<AppointmentOutcomesReportViewModel> GetAsync(
        int? facilityId, string? fromText, string? toText, int? practitionerId,
        CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(clinicTime.GetLocalNow());

        var facilities = await db.Facilities.AsNoTracking()
            .OrderByDescending(f => f.IsActive).ThenBy(f => f.Name).ThenBy(f => f.Id)
            .Select(f => new { f.Id, f.Name, f.IsActive })
            .ToListAsync(cancellationToken);

        var notices = new List<string>();

        var chosen = facilityId is int id ? facilities.FirstOrDefault(f => f.Id == id) : null;
        if (facilityId is not null && chosen is null)
            notices.Add("That facility was not found, so the first active facility is shown.");
        chosen ??= facilities.FirstOrDefault();

        // Same date rules as ManagerReportPageService.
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
        from ??= to.Value.AddDays(-(DefaultDays - 1));

        string? fromError = null, toError = null;
        if (from > to)
            fromError = "The From date must be on or before the To date.";
        else if (to.Value.DayNumber - from.Value.DayNumber + 1 > MaxDays)
            toError = $"Choose a range of {MaxDays} days or fewer.";

        var practitioners = chosen is null
            ? new List<(int Id, string Name, bool IsActive)>()
            : (await db.Practitioners.AsNoTracking()
                .Where(p => p.FacilityId == chosen.Id)
                .OrderByDescending(p => p.IsActive).ThenBy(p => p.FullName).ThenBy(p => p.Id)
                .Select(p => new { p.Id, p.FullName, p.IsActive })
                .ToListAsync(cancellationToken))
              .Select(p => (p.Id, Name: p.FullName, p.IsActive)).ToList();

        (int Id, string Name, bool IsActive)? chosenPractitioner = null;
        if (practitionerId is int pid)
        {
            var match = practitioners.FirstOrDefault(p => p.Id == pid);
            if (match.Id != 0) chosenPractitioner = match;
            else notices.Add("That practitioner was not found at this facility, so all practitioners are shown.");
        }

        var model = new AppointmentOutcomesReportViewModel
        {
            Facilities = facilities.Select(f => new SelectListItem(
                f.IsActive ? f.Name : $"{f.Name} (inactive)",
                f.Id.ToString(CultureInfo.InvariantCulture),
                f.Id == chosen?.Id)).ToList(),
            Practitioners = practitioners.Select(p => new SelectListItem(
                p.IsActive ? p.Name : $"{p.Name} (inactive)",
                p.Id.ToString(CultureInfo.InvariantCulture),
                p.Id == chosenPractitioner?.Id)).ToList(),
            FacilityId = chosen?.Id,
            PractitionerId = chosenPractitioner?.Id,
            FromText = from.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ToText = to.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Notice = notices.Count == 0 ? null : string.Join(" ", notices),
            FromError = fromError,
            ToError = toError
        };

        if (chosen is null || fromError is not null || toError is not null)
            return model;

        var start = from.Value.ToDateTime(TimeOnly.MinValue);
        var endExclusive = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var now = clinicTime.GetLocalNow();

        var query = db.Appointments.AsNoTracking()
            .Where(a => a.Practitioner.FacilityId == chosen.Id
                     && a.StartTime >= start && a.StartTime < endExclusive);

        if (chosenPractitioner?.Id is int pId)
            query = query.Where(a => a.PractitionerId == pId);

        var groups = await query
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int CountOf(string status) => groups.FirstOrDefault(g => g.Status == status)?.Count ?? 0;

        var total = groups.Sum(g => g.Count);
        var completed = CountOf(AppointmentStatuses.Completed);
        var missed = CountOf(AppointmentStatuses.Missed);
        var cancelled = CountOf(AppointmentStatuses.Cancelled);

        var awaiting = await query.CountAsync(
            a => a.Status == AppointmentStatuses.Scheduled && a.StartTime < now,
            cancellationToken);

        string noShowText;
        if (completed + missed == 0)
            noShowText = "No attendance recorded"; // same wording as the D2 tile
        else
            noShowText = ManagerReportPageService.Percent((decimal)missed / (completed + missed));

        model.Heading = $"{chosen.Name}, {ManagerReportPageService.RangeInWords(from.Value, to.Value)}"
                        + (chosenPractitioner is { } cp ? $" — {cp.Name}" : "");
        model.Tiles =
        [
            new("Total appointments", total.ToString(CultureInfo.InvariantCulture),
                "All statuses, by appointment date", "outcomes-total"),
            new("Completed consultations", completed.ToString(CultureInfo.InvariantCulture),
                "Marked attended", "outcomes-completed"),
            new("Did not attend", missed.ToString(CultureInfo.InvariantCulture),
                "Marked did not attend", "outcomes-missed"),
            new("Cancelled", cancelled.ToString(CultureInfo.InvariantCulture),
                "Cancelled appointments", "outcomes-cancelled"),
            new("Awaiting outcome", awaiting.ToString(CultureInfo.InvariantCulture),
                "Past start time, still Scheduled", "outcomes-awaiting"),
            new("No-show rate", noShowText,
                "Did not attend ÷ (completed + did not attend)", "outcomes-no-show")
        ];
        model.IsEmpty = total == 0;
        return model;
    }
}