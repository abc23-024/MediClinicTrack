namespace MediClinicTrack.Models
{
    // Reception: find a patient and book them an appointment (phone or walk-in).

    // One row in the search results. IdNumberMasked shows only the last 4 characters,
    // the same as the reception dashboard (StaffDashboardService.MaskIdNumber).
    public record PatientSearchRow(
        int PatientId,
        string FullName,
        DateOnly DateOfBirth,
        string IdType,
        string IdNumberMasked,
        bool IsActive);

    // GET /Reception/Patients (empty form) and POST /Reception/Patients (results)
    public class PatientSearchViewModel
    {
        public const int MinQueryLength = 2;
        public const int MaxResults = 20;

        public string Query { get; init; } = string.Empty;

        // False when nothing was typed or it was too short: the page shows the form and a hint.
        public bool Searched { get; init; }

        public IReadOnlyList<PatientSearchRow> Results { get; init; } = Array.Empty<PatientSearchRow>();

        // True when more patients matched than are shown.
        public bool MoreThanShown { get; init; }
    }

    // The patient the receptionist is booking for. Name and date of birth so they can check
    // it is the right person; no ID number or phone number.
    public record DeskPatientSummary(int PatientId, string FullName, DateOnly DateOfBirth, bool IsActive);

    // GET/POST /Reception/Patients/{patientId}/Request
    public class BookForPatientViewModel
    {
        public required DeskPatientSummary Patient { get; init; }

        // The same input (and so the same validation) as the patient's own request form.
        public AppointmentRequestInput Input { get; init; } = new();
    }
}
