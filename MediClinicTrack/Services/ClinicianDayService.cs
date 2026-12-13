using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// Task B2: "My day" on the Clinician dashboard.
// - only appointments whose practitioner is linked to the signed-in account (task B1)
// - one day in clinic local time; earliest first, cancelled ones after the others
// - the reason for visit is read through Appointment.AppointmentRequest, so it stays
//   encrypted in one place and is never copied
// - opening the day writes ONE ClinicianDayViewed audit row; its summary is the date only
public class ClinicianDayService
{
    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;
    private readonly AuditService _audit;

    public ClinicianDayService(ApplicationDbContext db, ClinicTime clinicTime, AuditService audit)
    {
        _db = db;
        _clinicTime = clinicTime;
        _audit = audit;
    }

    public DateOnly Today() => DateOnly.FromDateTime(_clinicTime.GetLocalNow());

    // Anything that isn't a valid yyyy-MM-dd date falls back to today (clinic time).
    public DateOnly ParseDateOrToday(string? value) => ConfirmationService.ParseDate(value) ?? Today();

    // Builds the day and records that the clinician viewed it. No audit row when the account
    // has no linked practitioner: then no patient data is shown.
    public async Task<ClinicianDayViewModel> OpenDayAsync(string userId, DateOnly date)
    {
        var day = await GetDayAsync(userId, date);
        if (day.IsLinked)
        {
            await _audit.RecordAsync(userId, AuditAction.ClinicianDayViewed, null,
                $"Viewed own appointments for {date:yyyy-MM-dd}");
        }
        return day;
    }

    // Read-only: no audit row. OpenDayAsync is what the page calls.
    public async Task<ClinicianDayViewModel> GetDayAsync(string userId, DateOnly date)
    {
        var practitioner = await _db.Practitioners
            .AsNoTracking()
            .Where(p => p.ApplicationUserId == userId)
            .Select(p => new { p.Id, p.FullName })
            .SingleOrDefaultAsync();

        if (practitioner == null)
            return new ClinicianDayViewModel { Date = date, Today = Today(), IsLinked = false };

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var rows = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.PractitionerId == practitioner.Id && a.StartTime >= dayStart && a.StartTime < dayEnd)
            .Select(a => new ClinicianDayRow(
                a.Id,
                a.StartTime,
                a.EndTime,
                a.Patient.FullName,
                a.Status,
                a.AppointmentRequest != null ? a.AppointmentRequest.Reason : null))
            .ToListAsync();

        return new ClinicianDayViewModel
        {
            Date = date,
            Today = Today(),
            IsLinked = true,
            PractitionerName = practitioner.FullName,
            Appointments = rows
                .OrderBy(r => r.Status == AppointmentStatuses.Cancelled)
                .ThenBy(r => r.StartTime)
                .ToList()
        };
    }
}
