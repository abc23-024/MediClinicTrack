using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace MediClinicTrack.Services;

// A finished CSV download: file name (ASCII only), the bytes, and the audit summary
// (ids and dates only, never a name).
public sealed record ReportCsvFile(string FileName, byte[] Content, string AuditSummary);

// "Export CSV" for the three aggregate Manager reports. Each export calls the SAME service
// as its page with the SAME filters, and writes the numbers the page shows, as the page
// shows them. Totals and practitioner (staff) names only: no patient data of any kind.
//
// Returns null when the filters are not valid for a file: a reversed or over-long range,
// an unknown facility, an unreadable date or a practitioner from another facility. The
// page would show a notice or an error for these, so the controller sends the user back there.
public sealed class ReportCsvExportService(
    ClinicTime clinicTime,
    ManagerReportPageService dashboard,
    AppointmentOutcomesReportService outcomes,
    PractitionerPerformanceService performance)
{
    public async Task<ReportCsvFile?> DashboardAsync(
        int? facilityId, string? from, string? to, CancellationToken cancellationToken = default)
    {
        var page = await dashboard.GetAsync(facilityId, from, to, cancellationToken);
        if (page.Notice is not null || page.Tiles is null || page.FacilityId is not int id)
            return null;

        var csv = Header("Manager dashboard totals", SelectedText(page.Facilities), null, page.FromText, page.ToText);
        csv.AddRow("Measure", "Value", "Notes");
        foreach (var tile in page.Tiles)
            csv.AddRow(tile.Label, tile.Value, tile.Note);

        return File("manager-dashboard", id, page.FromText, page.ToText, null, csv);
    }

    public async Task<ReportCsvFile?> AppointmentOutcomesAsync(
        int? facilityId, string? from, string? to, int? practitionerId, CancellationToken cancellationToken = default)
    {
        var page = await outcomes.GetAsync(facilityId, from, to, practitionerId, cancellationToken);
        if (page.Notice is not null || page.Tiles is null || page.FacilityId is not int id)
            return null;

        var practitioner = page.PractitionerId is null ? "All practitioners" : SelectedText(page.Practitioners);
        var csv = Header("Appointment outcomes", SelectedText(page.Facilities), practitioner, page.FromText, page.ToText);
        csv.AddRow("Measure", "Value", "Notes");
        foreach (var tile in page.Tiles)
            csv.AddRow(tile.Label, tile.Value, tile.Note);

        return File("appointment-outcomes", id, page.FromText, page.ToText, page.PractitionerId, csv);
    }

    public async Task<ReportCsvFile?> PractitionerPerformanceAsync(
        int? facilityId, int? practitionerId, string? from, string? to, CancellationToken cancellationToken = default)
    {
        var page = await performance.GetAsync(facilityId, practitionerId, from, to, cancellationToken);
        var filters = page.Filters;
        if (page.Error is not null || filters.Notice is not null || filters.Heading is null
            || filters.FacilityId is not int id)
            return null;

        var practitioner = page.SelectedId is int pid
            ? page.Practitioners.First(p => p.Id == pid).Name
            : "All practitioners";
        var csv = Header("Practitioner performance", SelectedText(filters.Facilities), practitioner,
            filters.FromText, filters.ToText);
        csv.AddRow("Practitioner", "Patients assisted", "Completed consultations", "Did not attend",
            "Cancelled", "Awaiting outcome", "No-show rate", "Follow-ups requested");
        foreach (var row in page.Rows)
            csv.AddRow(row.Name, Number(row.Patients), Number(row.Completed), Number(row.Missed),
                Number(row.Cancelled), Number(row.Awaiting), row.NoShowRate, Number(row.FollowUps));

        return File("practitioner-performance", id, filters.FromText, filters.ToText, page.SelectedId, csv);
    }

    // The short block at the top: what this file is, and for which filters.
    private CsvWriter Header(string report, string facility, string? practitioner, string from, string to)
    {
        var csv = new CsvWriter()
            .AddRow("Report", report)
            .AddRow("Facility", facility);
        if (practitioner is not null)
            csv.AddRow("Practitioner", practitioner);
        return csv
            .AddRow("From", from)
            .AddRow("To", to)
            .AddRow("Generated at (clinic time)",
                clinicTime.GetLocalNow().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            .AddBlankLine();
    }

    // The file name only uses the report's slug, ids and yyyy-MM-dd dates, so it is always ASCII.
    private static ReportCsvFile File(string slug, int facilityId, string from, string to, int? practitionerId, CsvWriter csv)
    {
        var fileName = $"{slug}_{Number(facilityId)}_{from}_{to}.csv";
        var scope = practitionerId is int pid ? $", practitioner {Number(pid)}" : "";
        var summary = $"Exported {slug} for facility {Number(facilityId)}{scope}, {from} to {to}";
        return new ReportCsvFile(fileName, csv.ToBytes(), summary);
    }

    private static string SelectedText(IEnumerable<SelectListItem> items) =>
        items.FirstOrDefault(i => i.Selected)?.Text ?? string.Empty;

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
