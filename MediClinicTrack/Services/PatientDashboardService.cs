using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services;

// US05 (5.4, credit Munashe): the data for the patient's own dashboard. Read-only.
// Every query is filtered by the signed-in account's user id (passed in by the controller
// from the login cookie), never by anything in the URL, so a patient only sees their own records.
public class PatientDashboardService
{
    public const int RecentRequestCount = 5;
    public const int PastAppointmentCount = 5;

    private readonly ApplicationDbContext _db;
    private readonly ClinicTime _clinicTime;

    public PatientDashboardService(ApplicationDbContext db, ClinicTime clinicTime)
    {
        _db = db;
        _clinicTime = clinicTime;
    }

    public async Task<PatientDashboardViewModel> GetAsync(string userId)
    {
        // Appointment times are stored in clinic time, so compare with clinic "now".
        var now = _clinicTime.GetLocalNow();

        var patientName = await _db.Patients
            .AsNoTracking()
            .Where(p => p.ApplicationUserId == userId)
            .Select(p => p.FullName)
            .FirstOrDefaultAsync();

        var upcoming = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.Patient.ApplicationUserId == userId
                        && a.Status == AppointmentStatuses.Scheduled
                        && a.StartTime >= now)
            .OrderBy(a => a.StartTime)
            .Select(a => new UpcomingAppointmentRow(
                a.StartTime,
                a.EndTime,
                a.Practitioner.FullName,
                a.Practitioner.Facility!.Name,
                _db.FollowUps.Any(f => f.BookedAppointmentId == a.Id)
                    ? "Follow-up"
                    : "Appointment"))
            .ToListAsync();

        var past = (await _db.Appointments
                .AsNoTracking()
                .Where(a => a.Patient.ApplicationUserId == userId && a.StartTime < now)
                .OrderByDescending(a => a.StartTime)
                .Take(PastAppointmentCount)
                .Select(a => new
                {
                    a.StartTime,
                    PractitionerName = a.Practitioner.FullName,
                    FacilityName = a.Practitioner.Facility!.Name,
                    a.Status
                })
                .ToListAsync())
            .Select(a => new PastAppointmentRow(
                a.StartTime,
                a.PractitionerName,
                a.FacilityName,
                PastStatusLabel(a.Status)))
            .ToList();

        var requests = await _db.AppointmentRequests
            .AsNoTracking()
            .Where(r => r.Patient.ApplicationUserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(RecentRequestCount)
            .Select(r => new
            {
                r.TrackingReference,
                FacilityName = r.Facility.Name,
                r.TargetDate,
                r.Status
            })
            .ToListAsync();

        return new PatientDashboardViewModel
        {
            PatientName = patientName,
            Today = DateOnly.FromDateTime(now),
            Upcoming = upcoming,
            Past = past,
            RecentRequests = requests
                .Select(r => new RecentRequestRow(
                    r.TrackingReference,
                    r.FacilityName,
                    r.TargetDate,
                    StatusLabel(r.Status)))
                .ToList()
        };
    }

    // Past appointments only (their start time has passed): a Scheduled one is still waiting
    // for the clinician to record the outcome, so patients read "Awaiting outcome". Every other
    // status uses the shared AppointmentStatuses.Label.
    public static string PastStatusLabel(string status) =>
        status == AppointmentStatuses.Scheduled ? "Awaiting outcome" : AppointmentStatuses.Label(status);

    // Wording patients see. Only "Pending" reads differently; the stored value is unchanged.
    public static string StatusLabel(string status) =>
        status == AppointmentRequestStatuses.Pending ? "Pending review" : status;
}