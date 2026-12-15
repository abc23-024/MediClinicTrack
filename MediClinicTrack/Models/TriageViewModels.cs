using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Models
{
    public class TriageRow
    {
        public int Id { get; init; }
        public string TrackingReference { get; init; } = string.Empty;
        public string PatientName { get; init; } = string.Empty;
        public string FacilityName { get; init; } = string.Empty;
        public DateOnly TargetDate { get; init; }
        public string ReasonPreview { get; init; } = string.Empty;
        public DateTime ReceivedLocal { get; init; }
        public int WaitingDays { get; init; }
    }

    public class TriageListViewModel
    {
        public List<TriageRow> Rows { get; init; } = new();
        public List<SelectListItem> Facilities { get; init; } = new();
        public int? FacilityId { get; init; }
        public DateOnly? Date { get; init; }
        public int Page { get; init; }
        public int PageCount { get; init; }
        public int TotalCount { get; init; }
        public string? Notice { get; set; }
        public string? SuccessMessage { get; set; }
        public bool HasFilters => FacilityId.HasValue || Date.HasValue;
    }
}