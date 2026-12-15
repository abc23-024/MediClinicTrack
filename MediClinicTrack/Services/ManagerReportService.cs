using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

public sealed class ManagerReportService(ApplicationDbContext db, ClinicTime clinicTime)
{
    // The range includes both dates. Each metric uses the clinic date relevant to its workflow.
    public async Task<ManagerReport> GetAsync(
        int facilityId, DateOnly from, DateOnly through, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var utcNow = clinicTime.GetUtcNow();
        var today = DateOnly.FromDateTime(ClinicTime.FromUtc(utcNow));
        var firstStart = from.ToDateTime(TimeOnly.MinValue);
        var appointments = db.Appointments
            .Where(a => a.Practitioner.FacilityId == facilityId && a.StartTime >= firstStart);
        if (through < DateOnly.MaxValue)
        {
            var endExclusive = through.AddDays(1).ToDateTime(TimeOnly.MinValue);
            appointments = appointments.Where(a => a.StartTime < endExclusive);
        }

        var byStatus = await appointments.GroupBy(a => a.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, cancellationToken);

        var pending = await db.AppointmentRequests
            .Where(r => r.FacilityId == facilityId && r.Status == AppointmentRequestStatuses.Pending
                && r.TargetDate >= from && r.TargetDate <= through)
            .GroupBy(r => r.FacilityId)
            .Select(group => new { Count = group.Count(), FirstReceivedAt = group.Min(r => r.CreatedAt) })
            .SingleOrDefaultAsync(cancellationToken);

        var open = await db.FollowUps
            .Where(f => f.Appointment.Practitioner.FacilityId == facilityId && f.Status == FollowUpStatuses.Open
                && f.DueBy >= from && f.DueBy <= through)
            .GroupBy(f => f.Appointment.Practitioner.FacilityId)
            .Select(group => new { Count = group.Count(), Overdue = group.Count(f => f.DueBy < today) })
            .SingleOrDefaultAsync(cancellationToken);

        return new ManagerReport(
            byStatus.Values.Sum(),
            byStatus.GetValueOrDefault(AppointmentStatuses.Completed),
            byStatus.GetValueOrDefault(AppointmentStatuses.Missed),
            byStatus.GetValueOrDefault(AppointmentStatuses.Cancelled),
            pending?.Count ?? 0,
            pending is null ? null : utcNow - pending.FirstReceivedAt,
            open?.Count ?? 0,
            open?.Overdue ?? 0);
    }
}
