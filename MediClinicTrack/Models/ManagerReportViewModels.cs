using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models;

// Task D2: the filters and tiles of the appointment report on the Manager dashboard.
// Totals only: nothing here can hold a patient name, reason or note.
public class ManagerReportSectionViewModel
{
    public IReadOnlyList<SelectListItem> Facilities { get; init; } = [];
    public int? FacilityId { get; init; }

    // What goes back into the date boxes (yyyy-MM-dd).
    public string FromText { get; init; } = string.Empty;
    public string ToText { get; init; } = string.Empty;

    // A plain notice (e.g. "dates not understood, defaults used").
    public string? Notice { get; init; }

    // Messages shown next to the field they belong to. Either one means no report.
    public string? FromError { get; init; }
    public string? ToError { get; init; }

    // "Gaborone Community Clinic, 15 Nov to 15 Dec 2026"
    public string? Heading { get; set; }

    // Null when there is no facility or the filters were refused.
    public IReadOnlyList<ReportTile>? Tiles { get; set; }

    // True when every count in the range is zero.
    public bool IsEmpty { get; set; }
}

// One report tile. Value is already in words ("25%", "2 days 3 hours").
public record ReportTile(string Label, string Value, string Note, string Id);
