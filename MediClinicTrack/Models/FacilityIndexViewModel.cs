namespace MediClinicTrack.Models
{
    // What the /Facility page needs: the list, plus the "Add facility" form
    // (so a failed post can show the typed values and the error next to the field).
    public class FacilityIndexViewModel
    {
        public IReadOnlyList<FacilityRow> Facilities { get; set; } = Array.Empty<FacilityRow>();
        public CreateFacilityViewModel Form { get; set; } = new();
    }

    // One row of the list. Only what the page shows, never the database entity.
    public record FacilityRow(int Id, string Name, string Location, bool IsActive);
}
