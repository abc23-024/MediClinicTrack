using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models;

// Task B3: Appointment outcomes report. Totals only — no patient-identifiable fields.
public class AppointmentOutcomesReportViewModel
{
    public IReadOnlyList<SelectListItem> Facilities { get; init; } = [];
    public IReadOnlyList<SelectListItem> Practitioners { get; init; } = [];
    public int? FacilityId { get; init; }
    public int? PractitionerId { get; init; }

    public string FromText { get; init; } = string.Empty;
    public string ToText { get; init; } = string.Empty;

    public string? Notice { get; init; }
    public string? FromError { get; init; }
    public string? ToError { get; init; }

    public string? Heading { get; set; }
    public IReadOnlyList<ReportTile>? Tiles { get; set; }
    public bool IsEmpty { get; set; }
}
