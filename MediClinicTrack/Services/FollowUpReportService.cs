using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Totals per practitioner only: no patient names or notes.
public sealed record FollowUpReportRow(
    string Practitioner, int Requested, int Open, int Booked, int Closed, int Overdue);

public sealed record FollowUpReportViewModel(
    ManagerReportSectionViewModel Filters, IReadOnlyList<FollowUpReportRow> Rows);

public sealed class FollowUpReportService(ApplicationDbContext db, ClinicTime clinicTime)
{
    // Both dates are included and apply to the follow-up due date.
    public async Task<IReadOnlyList<FollowUpReportRow>> GetAsync(
        int facilityId, DateOnly from, DateOnly through, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(clinicTime.GetLocalNow());

        var practitioners = await db.Practitioners.AsNoTracking()
            .Where(p => p.FacilityId == facilityId)
            .OrderBy(p => p.FullName)
            .Select(p => new { p.Id, p.FullName })
            .ToListAsync(cancellationToken);

        var counts = await db.FollowUps
            .Where(f => f.Appointment.Practitioner.FacilityId == facilityId
                && f.DueBy >= from && f.DueBy <= through)
            .GroupBy(f => f.Appointment.PractitionerId)
            .Select(g => new
            {
                PractitionerId = g.Key,
                Requested = g.Count(),
                Open = g.Count(f => f.Status == FollowUpStatuses.Open),
                Booked = g.Count(f => f.Status == FollowUpStatuses.Booked),
                Closed = g.Count(f => f.Status == FollowUpStatuses.Closed),
                Overdue = g.Count(f => f.Status == FollowUpStatuses.Open && f.DueBy < today)
            })
            .ToDictionaryAsync(x => x.PractitionerId, cancellationToken);

        // Practitioners with no follow-ups are listed with zeros.
        return practitioners.Select(p =>
        {
            var c = counts.GetValueOrDefault(p.Id);
            return new FollowUpReportRow(p.FullName, c?.Requested ?? 0, c?.Open ?? 0,
                c?.Booked ?? 0, c?.Closed ?? 0, c?.Overdue ?? 0);
        }).ToList();
    }

    public static DateOnly ParseBoxDate(string text) =>
        DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}