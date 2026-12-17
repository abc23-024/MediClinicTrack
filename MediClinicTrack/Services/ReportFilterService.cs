using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// B4: the filters every manager report page can share: facility, optional practitioner,
// From and To. Same rules as the dashboard: unreadable dates go back to the default range
// with a notice, and a reversed or over-long range is refused (ManagerReportPageService.CheckRange).
public sealed class ReportFilterService(ApplicationDbContext db, ClinicTime clinicTime)
{
    public async Task<ReportFilterViewModel> BuildAsync(
        int? facilityId, string? fromText, string? toText, int? practitionerId,
        string formAction, bool showPractitioner, CancellationToken cancellationToken = default)
    {
        var inv = CultureInfo.InvariantCulture;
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

        var from = ConfirmationService.ParseDate(fromText);
        var to = ConfirmationService.ParseDate(toText);
        var fromGiven = !string.IsNullOrWhiteSpace(fromText);
        var toGiven = !string.IsNullOrWhiteSpace(toText);
        if ((fromGiven && from is null) || (toGiven && to is null))
        {
            notices.Add($"A date was not understood, so the last {ManagerReportPageService.DefaultDays} days are shown.");
            from = null;
            to = null;
        }
        to ??= today;
        from ??= to.Value.AddDays(-(ManagerReportPageService.DefaultDays - 1));

        var (fromError, toError) = ManagerReportPageService.CheckRange(from.Value, to.Value);

        var practitionerItems = new List<SelectListItem>();
        int? chosenPractitionerId = null;
        if (showPractitioner && chosen is not null)
        {
            var practitioners = await db.Practitioners.AsNoTracking()
                .Where(p => p.FacilityId == chosen.Id)
                .OrderByDescending(p => p.IsActive).ThenBy(p => p.FullName).ThenBy(p => p.Id)
                .Select(p => new { p.Id, p.FullName, p.IsActive })
                .ToListAsync(cancellationToken);

            var picked = practitionerId is int pid ? practitioners.FirstOrDefault(p => p.Id == pid) : null;
            if (practitionerId is not null && picked is null)
                notices.Add("That practitioner does not work at this facility, so all practitioners are shown.");
            chosenPractitionerId = picked?.Id;

            practitionerItems.Add(new SelectListItem("All practitioners", "", chosenPractitionerId is null));
            practitionerItems.AddRange(practitioners.Select(p => new SelectListItem(
                p.IsActive ? p.FullName : $"{p.FullName} (inactive)",
                p.Id.ToString(inv),
                p.Id == chosenPractitionerId)));
        }

        return new ReportFilterViewModel
        {
            FormAction = formAction,
            ShowPractitioner = showPractitioner,
            Facilities = facilities
                .Select(f => new SelectListItem(
                    f.IsActive ? f.Name : $"{f.Name} (inactive)",
                    f.Id.ToString(inv),
                    f.Id == chosen?.Id))
                .ToList(),
            Practitioners = practitionerItems,
            FacilityId = chosen?.Id,
            FacilityName = chosen?.Name ?? string.Empty,
            PractitionerId = chosenPractitionerId,
            From = from.Value,
            To = to.Value,
            Notice = notices.Count == 0 ? null : string.Join(" ", notices),
            FromError = fromError,
            ToError = toError
        };
    }
}