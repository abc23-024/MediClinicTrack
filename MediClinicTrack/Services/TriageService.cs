using System.Globalization;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Services
{
    // US05 task 5.1: the reception triage list. Read-only. Booking is task 5.2.
    public class TriageService
    {
        public const int PageSize = 25;
        public const int PreviewLength = 80;

        private readonly ApplicationDbContext _db;
        private readonly ClinicTime _clinicTime;

        public TriageService(ApplicationDbContext db, ClinicTime clinicTime)
        {
            _db = db;
            _clinicTime = clinicTime;
        }

        // Anything that isn't a valid yyyy-MM-dd date is treated as "no date filter".
        public DateOnly? ParseDate(string? value)
        {
            if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) && date.Year is >= 2000 and <= 2100)
            {
                return date;
            }
            return null;
        }

        public async Task<TriageListViewModel> GetListAsync(int? facilityId, DateOnly? date, int page)
        {
            var query = _db.AppointmentRequests
                .AsNoTracking()
                .Where(r => r.Status == AppointmentRequestStatuses.Pending);

            if (facilityId is int f) query = query.Where(r => r.FacilityId == f);
            if (date is DateOnly d) query = query.Where(r => r.TargetDate == d);

            var total = await query.CountAsync();
            var pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
            page = Math.Clamp(page, 1, pageCount);

            // Oldest first: the request that has waited longest is at the top.
            var raw = await query
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Skip((page - 1) * PageSize)
                .Take(PageSize)
                .Select(r => new
                {
                    r.Id,
                    r.TrackingReference,
                    PatientName = r.Patient.FullName,
                    FacilityName = r.Facility.Name,
                    r.TargetDate,
                    r.Reason,
                    r.CreatedAt
                })
                .ToListAsync();

            // CreatedAt is stored in UTC. Work out the clinic's offset from ClinicTime
            // so no time zone is hard-coded here.
            var utcNow = _clinicTime.GetUtcNow();
            var localNow = _clinicTime.GetLocalNow();
            var offset = TimeSpan.FromMinutes(Math.Round((localNow - utcNow).TotalMinutes));
            var today = DateOnly.FromDateTime(localNow);

            var rows = raw.Select(r =>
            {
                var receivedLocal = r.CreatedAt + offset;
                var waiting = today.DayNumber - DateOnly.FromDateTime(receivedLocal).DayNumber;
                return new TriageRow
                {
                    Id = r.Id,
                    TrackingReference = r.TrackingReference,
                    PatientName = r.PatientName,
                    FacilityName = r.FacilityName,
                    TargetDate = r.TargetDate,
                    ReasonPreview = Preview(r.Reason),
                    ReceivedLocal = receivedLocal,
                    WaitingDays = Math.Max(0, waiting)
                };
            }).ToList();

            // All facilities, including inactive ones, because an old request may point to one.
            var facilityRows = await _db.Facilities
                .AsNoTracking()
                .OrderBy(x => x.Name)
                .Select(x => new { x.Id, x.Name, x.IsActive })
                .ToListAsync();

            var facilities = facilityRows
                .Select(x => new SelectListItem(x.IsActive ? x.Name : x.Name + " (inactive)", x.Id.ToString()))
                .ToList();

            return new TriageListViewModel
            {
                Rows = rows,
                Facilities = facilities,
                FacilityId = facilityId,
                Date = date,
                Page = page,
                PageCount = pageCount,
                TotalCount = total
            };
        }

        // The list shows only the start of what the patient wrote.
        public static string Preview(string reason)
        {
            var text = string.Join(' ', reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Length <= PreviewLength ? text : text[..PreviewLength].TrimEnd() + "…";
        }
    }
}