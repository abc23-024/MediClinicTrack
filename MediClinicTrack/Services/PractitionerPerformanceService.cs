using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

public record PractitionerPerformanceOption(int Id, string Name, bool Active);
public record PractitionerPerformanceRow(string Name, int Patients, int Completed, int Missed,
    int Cancelled, int Awaiting, int FollowUps)
{
    public string NoShowRate => Completed + Missed == 0 ? "N/A"
        : ManagerReportPageService.Percent((decimal)Missed / (Completed + Missed));
}

public record PractitionerPerformancePage(ManagerReportSectionViewModel Filters,
    IReadOnlyList<PractitionerPerformanceOption> Practitioners, int? SelectedId,
    IReadOnlyList<PractitionerPerformanceRow> Rows, string? Error = null);

public class PractitionerPerformanceService(ApplicationDbContext db, ClinicTime clock, ManagerReportPageService reports)
{
    public async Task<PractitionerPerformancePage> GetAsync(int? facilityId, int? practitionerId,
        string? from, string? to, CancellationToken token)
    {
        var filters = await reports.GetFiltersAsync(facilityId, from, to, token);
        var practitioners = db.Practitioners.AsNoTracking().Where(p => p.FacilityId == filters.FacilityId)
            .OrderBy(p => p.FullName).ThenBy(p => p.Id);
        var options = await practitioners.Select(p => new PractitionerPerformanceOption(p.Id, p.FullName, p.IsActive)).ToListAsync(token);
        if (practitionerId.HasValue && options.All(p => p.Id != practitionerId.Value))
            return new(filters, options, null, [], "Choose a practitioner at the selected facility.");
        if (filters.Heading is null)
            return new(filters, options, practitionerId, []);

        var start = DateOnly.ParseExact(filters.FromText, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue);
        var end = DateOnly.ParseExact(filters.ToText, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1).ToDateTime(TimeOnly.MinValue);
        var now = clock.GetLocalNow();
        var visits = db.Appointments.Where(a => a.StartTime >= start && a.StartTime < end);
        var rows = await practitioners.Where(p => practitionerId == null || p.Id == practitionerId)
            .Select(p => new PractitionerPerformanceRow(p.FullName,
                visits.Where(a => a.PractitionerId == p.Id && a.Status == AppointmentStatuses.Completed)
                    .Select(a => a.PatientId).Distinct().Count(),
                visits.Count(a => a.PractitionerId == p.Id && a.Status == AppointmentStatuses.Completed),
                visits.Count(a => a.PractitionerId == p.Id && a.Status == AppointmentStatuses.Missed),
                visits.Count(a => a.PractitionerId == p.Id && a.Status == AppointmentStatuses.Cancelled),
                visits.Count(a => a.PractitionerId == p.Id && a.Status == AppointmentStatuses.Scheduled && a.StartTime < now),
                db.FollowUps.Count(f => f.Appointment.PractitionerId == p.Id &&
                    f.Appointment.StartTime >= start && f.Appointment.StartTime < end)))
            .ToListAsync(token);
        return new(filters, options, practitionerId, rows);
    }
}
