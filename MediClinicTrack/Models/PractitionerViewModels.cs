using System.ComponentModel.DataAnnotations;

namespace MediClinicTrack.Models
{
    // ---- /Practitioner (list + "Add practitioner" form) ----

    // What the /Practitioner page needs: the list, the active facilities for the dropdown,
    // and the form (so a failed post shows the typed values and the error next to the field).
    public class PractitionerIndexViewModel
    {
        public IReadOnlyList<PractitionerRow> Practitioners { get; set; } = Array.Empty<PractitionerRow>();
        public IReadOnlyList<FacilityOption> ActiveFacilities { get; set; } = Array.Empty<FacilityOption>();
        public CreatePractitionerViewModel Form { get; set; } = new();

        // Task B1: linking a clinician account. Only a Manager sees the link dropdowns.
        public bool CanLinkClinicians { get; set; }
        public IReadOnlyList<ClinicianOption> AvailableClinicians { get; set; } = Array.Empty<ClinicianOption>();

        // A refused link: which row, and the message shown next to that row's dropdown.
        public int? LinkErrorPractitionerId { get; set; }
        public string? LinkError { get; set; }
    }

    // One row of the list. Only what the page shows, never the database entity.
    // LinkedClinician is the linked account's name and email, null when not linked.
    public record PractitionerRow(int Id, string FullName, string Specialty, string FacilityName, bool IsActive,
        string? LinkedUserId = null, string? LinkedClinician = null);

    // One entry in the "Clinician account" dropdown.
    public record ClinicianOption(string UserId, string Label);

    // One entry in the facility dropdown (active facilities only).
    public record FacilityOption(int Id, string Name);

    public class CreatePractitionerViewModel
    {
        [Required(ErrorMessage = "Enter the practitioner's full name.")]
        [StringLength(200, ErrorMessage = "Full name must be 200 characters or fewer.")]
        [Display(Name = "Full name")]
        public string FullName { get; set; } = string.Empty;

        [StringLength(100, ErrorMessage = "Specialty must be 100 characters or fewer.")]
        [Display(Name = "Specialty")]
        public string? Specialty { get; set; }

        // Nullable so "nothing picked" is a clear "required" error instead of a silent 0.
        [Required(ErrorMessage = "Choose a facility.")]
        [Display(Name = "Facility")]
        public int? FacilityId { get; set; }
    }

    // ---- /Practitioner/Hours/{id} (one practitioner's working hours) ----

    public class WorkingHoursPageViewModel
    {
        public int PractitionerId { get; set; }
        public string PractitionerName { get; set; } = string.Empty;
        public string FacilityName { get; set; } = string.Empty;
        public bool PractitionerIsActive { get; set; }
        public IReadOnlyList<WorkingHoursRow> Rows { get; set; } = Array.Empty<WorkingHoursRow>();
        public AddWorkingHoursViewModel Form { get; set; } = new();
    }

    // ---- /Practitioner/RemoveHours/{id}?hoursId=... (the "are you sure?" page) ----

    public class RemoveHoursViewModel
    {
        public int PractitionerId { get; set; }
        public string PractitionerName { get; set; } = string.Empty;
        public int HoursId { get; set; }
        public DayOfWeek Day { get; set; }
        public TimeSpan Start { get; set; }
        public TimeSpan End { get; set; }
        public int SlotLengthMinutes { get; set; }
    }

    public record WorkingHoursRow(int Id, DayOfWeek Day, TimeSpan Start, TimeSpan End, int SlotLengthMinutes);

    public class AddWorkingHoursViewModel
    {
        public const int MinSlotMinutes = 10;
        public const int MaxSlotMinutes = 120;

        [Required(ErrorMessage = "Choose a day.")]
        [Display(Name = "Day")]
        public DayOfWeek? DayOfWeek { get; set; }

        [Required(ErrorMessage = "Enter a start time.")]
        [Display(Name = "Start time")]
        public TimeSpan? StartTime { get; set; }

        [Required(ErrorMessage = "Enter an end time.")]
        [Display(Name = "End time")]
        public TimeSpan? EndTime { get; set; }

        [Required(ErrorMessage = "Enter the slot length.")]
        [Range(MinSlotMinutes, MaxSlotMinutes, ErrorMessage = "Slot length must be between 10 and 120 minutes.")]
        [Display(Name = "Slot length (minutes)")]
        public int? SlotLengthMinutes { get; set; }
    }
}
