using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models;

// B4: what the shared report filter bar shows, and what a report page needs to run.
public class ReportFilterViewModel
{
    public string FormAction { get; init; } = string.Empty;
    public bool ShowPractitioner { get; init; }

    public IReadOnlyList<SelectListItem> Facilities { get; init; } = [];
    public IReadOnlyList<SelectListItem> Practitioners { get; init; } = [];

    public int? FacilityId { get; init; }
    public string FacilityName { get; init; } = string.Empty;
    public int? PractitionerId { get; init; }

    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public string FromText => From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string ToText => To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string? Notice { get; init; }
    public string? FromError { get; init; }
    public string? ToError { get; init; }

    // True when a report page may run: a facility exists and the range is accepted.
    public bool CanReport => FacilityId.HasValue && FromError is null && ToError is null;
}